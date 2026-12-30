using Estafet.Scheduler.Runs;

namespace Estafet.Scheduler.Planning;

/// <summary>
/// Calculates when the remaining steps of a plan really start. Each device, vehicle and part keeps its
/// sequence of the plan, but a step waits for the late ones before it. Thus the result is the old plan
/// with the present state of the factory in it.
/// </summary>
internal sealed class PlanForecast
{
    private readonly RunFile _run;

    /// <summary>When each part can do its next step.</summary>
    private readonly Dictionary<string, TimeSpan> _parts;

    /// <summary>When each device and each place is free.</summary>
    private readonly Dictionary<string, TimeSpan> _free;

    /// <summary>Where each vehicle is free, and when.</summary>
    private readonly Dictionary<string, (string Area, TimeSpan Time)> _vehicles;

    /// <summary>When the vehicle for a part is at its start.</summary>
    private readonly Dictionary<string, TimeSpan> _calls;

    /// <summary>When the last transport of a part ended.</summary>
    private readonly Dictionary<string, TimeSpan> _transports = [];

    private PlanForecast(RunFile run, FactoryState state)
    {
        _run = run;
        _parts = state.Parts.ToDictionary(part => part.Part.Name, part => part.ReadyAt);
        _free = state.FreeAt.ToDictionary();
        _vehicles = state.Vehicles.ToDictionary(
            vehicle => vehicle.Name, vehicle => (vehicle.Area, vehicle.FreeAt));
        _calls = state.Vehicles
            .Where(vehicle => vehicle.Work is { Task: VehicleTask.Load })
            .ToDictionary(vehicle => vehicle.Work!.Part, vehicle => vehicle.FreeAt);
    }

    /// <summary>Returns the steps with their new times, in the sequence of the plan.</summary>
    /// <param name="run">The factory and the scenario.</param>
    /// <param name="state">Where all parts and vehicles are now.</param>
    /// <param name="steps">The steps of the plan that did not start, with times relative to the state.
    /// </param>
    public static IReadOnlyList<PlannedStep> Make(
        RunFile run, FactoryState state, IEnumerable<PlannedStep> steps)
    {
        PlanForecast forecast = new(run, state);
        return [.. steps.Select(forecast.Move)];
    }

    private PlannedStep Move(PlannedStep step)
    {
        TimeSpan ready = _parts[step.Part];
        TimeSpan duration = PlanTime.RoundUp(step.End - step.Start);
        switch (step)
        {
            case CarryStep carry:
                TimeSpan start = LatestFromNow(
                    ready, _free.GetValueOrDefault(carry.Device), _free.GetValueOrDefault(carry.To ?? ""));
                start = carry.To is null ? LatestFromNow(start, _calls.GetValueOrDefault(carry.Part)) : start;
                TimeSpan end = start + duration;
                _parts[carry.Part] = _free[carry.Device] = end;
                if (carry.From is string place)
                {
                    _free[place] = end;
                }

                return At(step, start, duration);
            case ProcessStep process:
                start = process.StartsOnTime ? LatestFromNow(ready, process.Start) : ready;
                _parts[process.Part] = start + duration;
                return At(step, start, duration);
            case TransportStep { Task: TransportTask.BringVehicle } bring:
                (string area, TimeSpan freeAt) = _vehicles[bring.Vehicle];
                start = LatestFromNow(freeAt, _transports.GetValueOrDefault(bring.Part));
                duration = area == bring.StartArea
                    ? TimeSpan.Zero
                    : PlanTime.RoundUp(
                        _run.Fleet?.TripTime(area, bring.StartArea) ?? bring.End - bring.Start);
                _calls[bring.Part] = start + duration;
                _vehicles[bring.Vehicle] = (bring.StartArea, start + duration);
                return At(step, start, duration);
            case TransportStep { Task: TransportTask.Drive } drive:
                _parts[drive.Part] = ready + duration;
                _vehicles[drive.Vehicle] = (drive.EndArea, ready + duration);
                return At(step, ready, duration);
            case TransportStep release:
                start = LatestFromNow(ready, _calls.GetValueOrDefault(release.Part));
                _transports[release.Part] = start;
                // A vehicle can also leave without the part, and it is then still at the start.
                _vehicles[release.Vehicle] = _vehicles[release.Vehicle] with { Time = start };
                return At(step, start, duration);
            default:
                throw new NotSupportedException($"The step {step} is unknown.");
        }
    }

    private static PlannedStep At(PlannedStep step, TimeSpan start, TimeSpan duration) =>
        step with { Start = start, End = start + duration };

    /// <summary>No step starts in the past.</summary>
    private static TimeSpan LatestFromNow(params ReadOnlySpan<TimeSpan> times) =>
        PlanTime.Latest(TimeSpan.Zero, PlanTime.Latest(times));
}
