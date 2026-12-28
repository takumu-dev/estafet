using Estafet.Scheduler.Planning;

namespace Estafet.Scheduler.Execution;

/// <summary>Changes the state of the factory, one step after the other.</summary>
internal sealed class StateChange
{
    private readonly Dictionary<string, PartState> _parts;
    private readonly Dictionary<string, VehicleState> _vehicles;
    private readonly Dictionary<string, TimeSpan> _freeAt = [];

    /// <summary>The vehicle that does the transport of each part.</summary>
    private readonly Dictionary<string, string> _carriers = [];

    /// <param name="start">The state before the first step.</param>
    /// <param name="phases">What the next plan must do with each part.</param>
    public StateChange(FactoryState start, IReadOnlyDictionary<string, PartPhase> phases)
    {
        _parts = start.Parts.ToDictionary(
            part => part.Part.Name, part => part with { Phase = phases[part.Part.Name] });
        _vehicles = start.Vehicles.ToDictionary(vehicle => vehicle.Name);
    }

    public FactoryState State => new([.. _parts.Values], [.. _vehicles.Values], _freeAt);

    /// <summary>Does a step.</summary>
    /// <param name="step">The step. Its vehicle is the real one.</param>
    /// <param name="end">When the step ends. This time can be in the past.</param>
    public void Do(PlannedStep step, TimeSpan end)
    {
        switch (step)
        {
            case CarryStep carry:
                Carry(carry, end);
                break;
            case ProcessStep process:
                PartState part = _parts[process.Part];
                _parts[process.Part] = part with
                {
                    ReadyAt = end,
                    StepsDone = part.StepsDone + 1,
                    LastProcess = new DoneProcess(process.Device, end),
                };
                break;
            case TransportStep transport:
                Transport(transport, end);
                break;
            default:
                throw new NotSupportedException($"The step {step} is unknown.");
        }
    }

    private void Carry(CarryStep carry, TimeSpan end)
    {
        _parts[carry.Part] = _parts[carry.Part] with { Place = carry.To, ReadyAt = end };
        if (end > TimeSpan.Zero)
        {
            _freeAt[carry.Device] = end;
            if (carry.From is string place)
            {
                _freeAt[place] = end;
            }
        }

        if (carry.To is null)
        {
            ChangeWork(carry.Part, VehicleTask.Drive, end);
        }

        if (carry.From is null)
        {
            ChangeWork(carry.Part, VehicleTask.Leave, end);
        }
    }

    private void Transport(TransportStep transport, TimeSpan end)
    {
        switch (transport.Task)
        {
            case TransportTask.BringVehicle:
                _carriers[transport.Part] = transport.Vehicle;
                _vehicles[transport.Vehicle] = new VehicleState(
                    transport.Vehicle,
                    transport.StartArea,
                    end,
                    new VehicleWork(
                        transport.Part, transport.StartArea, transport.EndArea, VehicleTask.Load));
                break;
            case TransportTask.Drive:
                ChangeWork(transport.Part, VehicleTask.Unload, end);
                string vehicle = _carriers[transport.Part];
                _vehicles[vehicle] = _vehicles[vehicle] with { Area = transport.EndArea };
                _parts[transport.Part] = _parts[transport.Part] with { ReadyAt = end };
                break;
            case TransportTask.ReleaseVehicle:
                vehicle = _carriers[transport.Part];
                _vehicles[vehicle] = _vehicles[vehicle] with { FreeAt = end, Work = null };
                break;
            default:
                throw new NotSupportedException($"The task {transport.Task} is unknown.");
        }
    }

    private void ChangeWork(string part, VehicleTask task, TimeSpan end)
    {
        string vehicle = _carriers[part];
        if (_vehicles[vehicle] is { Work: VehicleWork work } before)
        {
            _vehicles[vehicle] = before with { FreeAt = end, Work = work with { Task = task } };
        }
    }
}
