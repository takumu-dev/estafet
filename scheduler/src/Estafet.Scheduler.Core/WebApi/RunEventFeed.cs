using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Estafet.Scheduler.Execution;
using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.Runs;

namespace Estafet.Scheduler.WebApi;

/// <summary>Sends the events of the run to all open web pages.</summary>
internal sealed class RunEventFeed : IRunObserver, IRunEventReader
{
    private readonly Lock _lock = new();
    private readonly HashSet<Channel<RunEventMessage>> _readers = [];
    private readonly IRunClock _clock;
    private bool _isClosed;

    /// <summary>Makes the feed.</summary>
    /// <param name="clock">The clock of the run.</param>
    /// <param name="lifetime">Tells when the scheduler stops. An open page must not delay this.
    /// </param>
    public RunEventFeed(IRunClock clock, IHostApplicationLifetime lifetime)
    {
        _clock = clock;
        _ = lifetime.ApplicationStopping.Register(Close);
    }

    public void Observe(RunEvent runEvent)
    {
        RunEventMessage? message = Translate(runEvent);
        if (message is null)
        {
            return;
        }

        lock (_lock)
        {
            foreach (Channel<RunEventMessage> reader in _readers)
            {
                _ = reader.Writer.TryWrite(message);
            }
        }
    }

    public async IAsyncEnumerable<RunEventMessage> ReadAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var channel = Channel.CreateUnbounded<RunEventMessage>();
        lock (_lock)
        {
            _ = _readers.Add(channel);
            if (_isClosed)
            {
                channel.Writer.Complete();
            }
        }

        try
        {
            yield return new RunEventMessage(RunEventKind.Connected, _clock.Now.TotalSeconds);
            await foreach (
                RunEventMessage message in channel.Reader.ReadAllAsync(cancellationToken))
            {
                yield return message;
            }
        }
        finally
        {
            lock (_lock)
            {
                _ = _readers.Remove(channel);
            }
        }
    }

    private void Close()
    {
        lock (_lock)
        {
            _isClosed = true;
            foreach (Channel<RunEventMessage> reader in _readers)
            {
                reader.Writer.Complete();
            }
        }
    }

    private static RunEventMessage? Translate(RunEvent runEvent)
    {
        double time = runEvent.Time.TotalSeconds;
        return runEvent switch
        {
            DeviceReady => new(RunEventKind.DeviceReady, time),
            PlanMade => new(RunEventKind.NewPlan, time),
            RunStarted => new(RunEventKind.RunStarted, time),
            PartArrived => new(RunEventKind.PartArrived, time),
            PartRejected => new(RunEventKind.PartRejected, time),
            StepStarted started => new(RunEventKind.StepStarted, time, started.Step.Number),
            OrderReported { Report: { IsFinal: false, Vehicle: not null } } reported =>
                new(RunEventKind.StepChanged, time, reported.Step.Number),
            StepEnded ended => new(RunEventKind.StepEnded, time, ended.Step.Number),
            RunEnded { Outcome: RunOutcome.Failed } => new(RunEventKind.Error, time),
            RunEnded => new(RunEventKind.RunEnded, time),
            _ => null,
        };
    }
}
