using System.Collections.Concurrent;
using Estafet.Scheduler.GrpcConnections;

namespace Acme.Device;

/// <summary>What the scheduler asks for.</summary>
internal sealed record NewInspection(int Number, int Program);

/// <summary>What the machine says about an inspection.</summary>
internal abstract record Answer
{
    public sealed record Busy : Answer;

    public sealed record Ended(bool IsGood) : Answer;

    public sealed record Refused(int Status, string Message) : Answer;
}

/// <summary>Does one inspection at a time. Each one ends at a time of the run.</summary>
/// <param name="clock">The clock of the run.</param>
/// <param name="hardware">Knows the part in the machine.</param>
/// <param name="durations">The time of each program.</param>
internal sealed class Inspections(
    RunClock clock, MachineHardware hardware, IReadOnlyDictionary<int, TimeSpan> durations)
    : IDisposable
{
    private readonly SemaphoreSlim _oneStart = new(1);
    private readonly ConcurrentDictionary<int, Inspection> _inspections = new();

    /// <summary>The machine works on a part now.</summary>
    public bool IsBusy => _inspections.Values.Any(inspection => inspection.End > clock.Now);

    public void Dispose() => _oneStart.Dispose();

    /// <summary>Starts an inspection. The same number again does not start a second one.</summary>
    public async Task<Answer> StartAsync(NewInspection request, CancellationToken cancellationToken)
    {
        await _oneStart.WaitAsync(cancellationToken);
        try
        {
            return _inspections.ContainsKey(request.Number)
                ? Get(request.Number)
                : await StartNewAsync(request, cancellationToken);
        }
        finally
        {
            _ = _oneStart.Release();
        }
    }

    public Answer Get(int number) =>
        !_inspections.TryGetValue(number, out Inspection? inspection)
            ? new Answer.Refused(404, $"The inspection {number} is unknown.")
            : inspection.End > clock.Now ? new Answer.Busy() : new Answer.Ended(inspection.IsGood);

    private async Task<Answer> StartNewAsync(
        NewInspection request, CancellationToken cancellationToken)
    {
        if (!durations.TryGetValue(request.Program, out TimeSpan duration))
        {
            return new Answer.Refused(400, $"The program {request.Program} is unknown.");
        }

        if (IsBusy)
        {
            return new Answer.Refused(409, "The machine is busy.");
        }

        PlannedStep? step;
        try
        {
            step = await hardware.StartAsync(request.Number, cancellationToken);
        }
        catch (Exception error) when (GrpcConnection.IsProblem(error, cancellationToken))
        {
            // With this status, the plugin tries again.
            return new Answer.Refused(503, GrpcConnection.ReasonOf(error));
        }

        if (step is null)
        {
            return new Answer.Refused(409, "There is no part in the machine.");
        }

        _inspections[request.Number] =
            new Inspection(clock.Now + duration + step.ExtraTime, step.IsGood);
        return Get(request.Number);
    }

    private sealed record Inspection(TimeSpan End, bool IsGood);
}
