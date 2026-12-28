using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.Runs;

namespace Estafet.Scheduler.Planning;

/// <summary>
/// Checks that a plan obeys all rules of the factory, and measures how good it is. It looks only at the
/// steps and uses no code of the planner, so that it can find the errors of the planner.
/// </summary>
internal sealed class PlanCheck
{
    private readonly RunFile _run;
    private readonly IReadOnlyList<Part> _parts;
    private readonly IReadOnlyList<PlannedStep> _steps;
    private readonly Dictionary<string, Place> _places;

    /// <summary>When each place and each device has a part.</summary>
    private readonly List<Use> _uses = [];

    /// <summary>When a part needs one of the waiting places in an area.</summary>
    private readonly List<Use> _stays = [];

    private int _rejected;
    private int _late;

    private PlanCheck(RunFile run, IReadOnlyList<Part> parts, IReadOnlyList<PlannedStep> steps)
    {
        _run = run;
        _parts = parts;
        _steps = steps;
        _places = run.Places.ToDictionary(place => place.Name);
    }

    /// <summary>Returns how good the plan is, or the first problem.</summary>
    /// <param name="run">The factory and the scenario.</param>
    /// <param name="parts">The parts that must be in the plan.</param>
    /// <param name="steps">The steps, in the sequence of their start.</param>
    public static Checked<PlanQuality> Check(
        RunFile run, IReadOnlyList<Part> parts, IReadOnlyList<PlannedStep> steps)
    {
        PlanCheck check = new(run, parts, steps);
        // The check stops at the first problem, so each rule can rely on the rules before it.
        return check.Problems().FirstOrDefault() is string problem
            ? new Checked<PlanQuality>.NotValid(problem)
            : new Checked<PlanQuality>.Valid(new PlanQuality(
                check._rejected,
                check._late,
                steps.Select(step => step.End).DefaultIfEmpty().Max()));
    }

    /// <summary>Each check runs only when the checks before it found no problem.</summary>
    private IEnumerable<string> Problems() => SequenceProblems()
        .Concat(_parts.SelectMany(PartProblems))
        .Concat(VehicleProblems())
        .Concat(UseProblems())
        .Concat(AreaProblems());

    private IEnumerable<string> SequenceProblems()
    {
        for (int index = 0; index < _steps.Count; index++)
        {
            PlannedStep step = _steps[index];
            if (step.Number != index + 1)
            {
                yield return $"The step {step.Number} has a wrong number.";
            }

            if (index > 0 && step.Start < _steps[index - 1].Start)
            {
                yield return $"The step {step.Number} starts before the step {step.Number - 1}.";
            }

            if (_parts.All(part => part.Name != step.Part))
            {
                yield return $"The step {step.Number} is for the unknown part {step.Part}.";
            }

            if (_run.Devices.All(device => device.Name != step.Device)
                || (step is TransportStep && step.Device != _run.Fleet?.Manager.Name))
            {
                yield return $"The step {step.Number} is for the unknown device {step.Device}.";
            }
        }
    }

    /// <summary>Follows a part from place to place.</summary>
    private IEnumerable<string> PartProblems(Part part)
    {
        // An empty place is the vehicle.
        string? place = part.Start;
        string area = _places[part.Start].Area;
        TimeSpan since = TimeSpan.Zero;
        TimeSpan freeAt = TimeSpan.Zero;
        TimeSpan? inAreaSince = NeedsWaitingPlace(place) ? TimeSpan.Zero : null;
        List<Process> processes = [];
        foreach (PlannedStep step in _steps.Where(step => step.Part == part.Name
            && step is not TransportStep { Task: not TransportTask.Drive }))
        {
            if (step.Start < freeAt)
            {
                yield return $"The part {part.Name} does two steps at the same time.";
            }

            foreach (string problem in StepProblems(part, step, place, area))
            {
                yield return problem;
            }

            freeAt = step.End;
            switch (step)
            {
                case CarryStep carry:
                    _uses.Add(new Use(carry.Device, part.Name, carry.Start, carry.End));
                    if (place is not null)
                    {
                        _uses.Add(new Use(place, part.Name, since, carry.End));
                    }

                    if (inAreaSince is TimeSpan start && !NeedsWaitingPlace(carry.To))
                    {
                        _stays.Add(new Use(area, part.Name, start, carry.End));
                        inAreaSince = null;
                    }
                    else if (inAreaSince is null && NeedsWaitingPlace(carry.To))
                    {
                        inAreaSince = carry.Start;
                    }

                    (place, since) = (carry.To, carry.Start);
                    break;
                case TransportStep drive:
                    area = drive.EndArea;
                    break;
                case ProcessStep process when MachineOf(process) is Machine machine:
                    processes.Add(new Process(process, machine.Type));
                    break;
                default:
                    break;
            }
        }

        if (place is null || _places[place].Type != part.EndType)
        {
            yield return $"The part {part.Name} is not at its end.";
            yield break;
        }

        _uses.Add(new Use(place, part.Name, since, TimeSpan.MaxValue));
        if (inAreaSince is TimeSpan last)
        {
            _stays.Add(new Use(area, part.Name, last, TimeSpan.MaxValue));
        }

        if (!part.Steps.Select(step => (step.MachineType, step.Program)).SequenceEqual(
            processes.Select(process => (process.MachineType, process.Step.Program))))
        {
            yield return $"The part {part.Name} does not have the processes of its route.";
        }

        foreach (string problem in LimitProblems(processes))
        {
            yield return problem;
        }
    }

    /// <summary>A part in a machine keeps its waiting place.</summary>
    private bool NeedsWaitingPlace(string? place) =>
        place is not null && _places[place].Type is PlaceType.Waiting or PlaceType.Machine;

    /// <summary>Checks one step of a part.</summary>
    /// <param name="part">The part.</param>
    /// <param name="step">The step.</param>
    /// <param name="place">Where the part is before the step, or null for a vehicle.</param>
    /// <param name="area">The area where it is.</param>
    private IEnumerable<string> StepProblems(
        Part part, PlannedStep step, string? place, string area) => step switch
        {
            CarryStep carry => CarryProblems(part, carry, place, area),
            ProcessStep process => ProcessProblems(part, process, place),
            TransportStep drive when place is not null || drive.StartArea != area =>
                [$"The part {part.Name} is not on the vehicle of the step {drive.Number}."],
            TransportStep => [],
            _ => [$"The step {step.Number} is unknown."],
        };

    private IEnumerable<string> CarryProblems(
        Part part, CarryStep step, string? place, string area)
    {
        if (step.From != place)
        {
            yield return $"The part {part.Name} is not where the step {step.Number} takes it.";
        }

        foreach (string end in new[] { step.From, step.To }.OfType<string>())
        {
            if (_places.GetValueOrDefault(end)?.Area != area)
            {
                yield return $"The place {end} of the step {step.Number} is not in the area {area}.";
            }
        }

        if (ReachOf(step, area) is not Reach reach)
        {
            yield return $"The device {step.Device} cannot reach the places of the step {step.Number}.";
            yield break;
        }

        if (!reach.AcceptedTypes.Contains(part.Type))
        {
            yield return $"The device {step.Device} does not accept the part {part.Name}.";
        }

        if (step.End - step.Start != reach.Duration)
        {
            yield return WrongDuration(step);
        }
    }

    /// <summary>Returns what the device of a movement can do, or null when it cannot reach the places.
    /// Only a storage robot reaches a cell, and an arm knows the dock only from the vehicle.</summary>
    private Reach? ReachOf(CarryStep step, string area)
    {
        if (step is StorageStep storage)
        {
            StorageRobot? robot = _run.StorageRobots.SingleOrDefault(
                robot => robot.Name == step.Device);
            string? cell = robot?.Cells.SingleOrDefault(
                cell => cell.Row == storage.Row && cell.Column == storage.Column)?.Place;
            (string?, string?) expected = storage.Task is StorageTask.Store
                ? (robot?.Incoming, cell)
                : (cell, robot?.Outgoing);
            return robot is not null && cell is not null && expected == (step.From, step.To)
                ? new Reach(robot.PlannedMove, robot.AcceptedTypes)
                : null;
        }

        Arm? arm = _run.Arms.SingleOrDefault(arm => arm.Name == step.Device && arm.Area == area);
        return arm is not null
            && new[] { step.From, step.To }.OfType<string>().All(
                place => _places[place].Type is not PlaceType.Storage and not PlaceType.Dock)
            ? new Reach(_run.PlannedArmMove, arm.AcceptedTypes)
            : null;
    }

    private IEnumerable<string> ProcessProblems(Part part, ProcessStep step, string? place)
    {
        Machine? machine = MachineOf(step);
        if (machine is null || place != machine.Name)
        {
            yield return $"The part {part.Name} is not in the machine of the step {step.Number}.";
            yield break;
        }

        if (!machine.AcceptedTypes.Contains(part.Type))
        {
            yield return $"The device {machine.Name} does not accept the part {part.Name}.";
        }

        if (_run.Programs.SingleOrDefault(program => program.MachineType == machine.Type
            && program.Number == step.Program)?.Duration != step.End - step.Start)
        {
            yield return WrongDuration(step);
        }
    }

    private Machine? MachineOf(ProcessStep step) =>
        _run.Machines.SingleOrDefault(machine => machine.Name == step.Device);

    /// <summary>Counts the waits that are too long.</summary>
    private IEnumerable<string> LimitProblems(IReadOnlyList<Process> processes)
    {
        bool isRejected = false;
        foreach (((ProcessStep first, string after), (ProcessStep next, string before))
            in processes.Zip(processes.Skip(1)))
        {
            // Two programs in the same machine have no wait.
            TimeLimit? limit = first.Device == next.Device ? null : _run.TimeLimits.FirstOrDefault(
                limit => limit.After == after && limit.Before == before);
            if (limit is null)
            {
                continue;
            }

            if (!first.StartsOnTime)
            {
                yield return
                    $"The step {first.Number} starts a time limit, but it can start too early.";
            }

            TimeSpan wait = next.Start - first.End;
            _late += wait > limit.Planned ? 1 : 0;
            isRejected |= wait > limit.Maximum;
        }

        _rejected += isRejected ? 1 : 0;
    }

    /// <summary>Follows each vehicle from transport to transport.</summary>
    private IEnumerable<string> VehicleProblems()
    {
        foreach (IGrouping<string, TransportStep> group in
            _steps.OfType<TransportStep>().GroupBy(step => step.Vehicle))
        {
            if (_run.Fleet?.Vehicles.SingleOrDefault(entry => entry.Name == group.Key)
                is not Vehicle vehicle)
            {
                yield return $"The vehicle {group.Key} is unknown.";
                yield break;
            }

            string area = _places[vehicle.Start].Area;
            TimeSpan freeAt = TimeSpan.Zero;
            foreach (TransportStep[] tasks in group.Chunk(3))
            {
                if (!tasks.Select(step => step.Task).SequenceEqual(Enum.GetValues<TransportTask>())
                    || tasks.DistinctBy(step => (step.Part, step.StartArea, step.EndArea)).Count() > 1
                    || tasks[0].Start < freeAt)
                {
                    yield return $"The vehicle {vehicle.Name} does two transports at the same time.";
                    yield break;
                }

                foreach (string problem in TransportProblems(area, tasks[0], tasks[1], tasks[2]))
                {
                    yield return problem;
                }

                freeAt = tasks[2].End;
                area = tasks[2].EndArea;
            }
        }
    }

    /// <summary>An arm loads the vehicle after it came and before it drives, and an arm unloads it after
    /// that. The numbers must also have this sequence, because steps can start at the same time.</summary>
    private IEnumerable<string> TransportProblems(
        string area, TransportStep bring, TransportStep drive, TransportStep release)
    {
        if (bring.End - bring.Start != TripTime(area, bring.StartArea))
        {
            yield return WrongDuration(bring);
        }

        if (drive.End - drive.Start != TripTime(drive.StartArea, drive.EndArea))
        {
            yield return WrongDuration(drive);
        }

        if (release.End != release.Start)
        {
            yield return WrongDuration(release);
        }

        MoveStep[] moves =
        [
            .. _steps.OfType<MoveStep>().Where(step => step.Part == bring.Part
                && step.Start >= bring.End
                && step.End <= release.Start
                && (step.From is null || step.To is null)),
        ];
        if (moves is not [{ To: null } load, { From: null } unload]
            || load.End > drive.Start
            || unload.Start < drive.End
            || !IsInSequence(bring, load, drive, unload, release))
        {
            yield return
                $"The arms do not load and unload the vehicle {bring.Vehicle} for the step "
                + $"{drive.Number}.";
        }

        // The arms and the fleet manager know a transport by its part.
        if (_steps.OfType<TransportStep>().Any(other => other.Part == bring.Part
            && other.Vehicle != bring.Vehicle
            && other.Start < release.End
            && other.End > bring.Start))
        {
            yield return $"The part {bring.Part} has two transports at the same time.";
        }
    }

    private static bool IsInSequence(params PlannedStep[] steps) =>
        steps.Zip(steps.Skip(1)).All(pair => pair.First.Number < pair.Second.Number);

    /// <summary>Returns the time of a trip, or null when there is no way. This is not the code that the
    /// planner uses.</summary>
    private TimeSpan? TripTime(string startArea, string endArea) => startArea == endArea
        ? TimeSpan.Zero
        : _run.Fleet?.PlannedTransports.FirstOrDefault(
            trip => trip.StartArea == startArea && trip.EndArea == endArea)?.Duration;

    /// <summary>A device does one step at a time, and a place has one part at a time.</summary>
    private IEnumerable<string> UseProblems() =>
        from uses in _uses.GroupBy(use => use.Name)
        let inSequence = uses.OrderBy(use => use.Start).ThenBy(use => use.End).ToArray()
        from pair in inSequence.Zip(inSequence.Skip(1))
        where pair.Second.Start < pair.First.End
        select $"{uses.Key} has the parts {pair.First.Part} and {pair.Second.Part} at the same time.";

    /// <summary>An area never has more parts than waiting places, so that each machine can become
    /// empty. An area without waiting places has no limit.</summary>
    private IEnumerable<string> AreaProblems() =>
        from area in _stays.GroupBy(stay => stay.Name)
        let limit = _run.Places.Count(
            place => place.Type is PlaceType.Waiting && place.Area == area.Key)
        from stay in area
        let parts = area.Count(other => other.Start <= stay.Start && other.End > stay.Start)
        where limit > 0 && parts > limit
        select $"The area {area.Key} has {parts} parts, but only {limit} waiting places.";

    private static string WrongDuration(PlannedStep step) =>
        $"The step {step.Number} has a wrong duration.";

    /// <summary>The time in which something is only for one part.</summary>
    private sealed record Use(string Name, string Part, TimeSpan Start, TimeSpan End);

    /// <summary>A process of a part, and the type of its machine.</summary>
    private sealed record Process(ProcessStep Step, string MachineType);

    /// <summary>What the device of a movement can do.</summary>
    private sealed record Reach(TimeSpan Duration, IReadOnlyList<string> AcceptedTypes);
}
