using Estafet.Scheduler.Runs;

namespace Estafet.Scheduler.Planning;

/// <summary>The most simple planner: one part after the other, and one step at a time.</summary>
internal static class SequencePlanner
{
    public static PlanningResult MakePlan(RunFile run, TimeSpan start)
    {
        Draft draft = new(run, start);
        foreach (Part part in run.Parts)
        {
            if (draft.AddPart(part) is string problem)
            {
                return new PlanningResult.NotPossible(problem);
            }
        }

        return new PlanningResult.Found(draft.Steps);
    }

    /// <summary>A plan that is not complete, with the place of each part after the last step.</summary>
    private sealed class Draft(RunFile run, TimeSpan start)
    {
        private readonly HashSet<string> _usedPlaces = [.. run.Parts.Select(part => part.Start)];
        private readonly Dictionary<string, Place> _places =
            run.Places.ToDictionary(place => place.Name);
        private TimeSpan _time = start;

        public List<PlannedStep> Steps { get; } = [];

        /// <summary>Adds the full way of a part. Returns the reason when this is not possible.</summary>
        public string? AddPart(Part part)
        {
            Place place = _places[part.Start];
            foreach (RouteStep step in part.Steps)
            {
                Machine? machine = run.Machines.FirstOrDefault(
                    machine => machine.Type == step.MachineType
                        && machine.Area == place.Area
                        && machine.AcceptedTypes.Contains(part.Type));
                ProcessProgram? program = run.Programs.FirstOrDefault(
                    program => program.MachineType == step.MachineType
                        && program.Number == step.Program);
                if (machine is null || program is null)
                {
                    return $"No machine can do the step {step.MachineType} {step.Program} "
                        + $"of the part {part.Name}.";
                }

                if (Move(part, place, _places[machine.Name]) is string problem)
                {
                    return problem;
                }

                place = _places[machine.Name];
                TimeSpan end = _time + program.Duration;
                Steps.Add(new ProcessStep(
                    Steps.Count + 1, part.Name, machine.Name, _time, end, program.Number));
                _time = end;
            }

            if (place.Type == part.EndType)
            {
                return null;
            }

            Place? target = run.Places.FirstOrDefault(
                target => target.Type == part.EndType
                    && target.Area == place.Area
                    && !_usedPlaces.Contains(target.Name));
            return target is null
                ? $"There is no free place for the part {part.Name}."
                : Move(part, place, target);
        }

        private string? Move(Part part, Place from, Place to)
        {
            if (from == to)
            {
                return null;
            }

            Arm? arm = run.Arms.FirstOrDefault(
                arm => arm.Area == from.Area && arm.AcceptedTypes.Contains(part.Type));
            if (arm is null)
            {
                return $"No arm can take the part {part.Name} from the place {from.Name}.";
            }

            TimeSpan end = _time + run.PlannedArmMove;
            Steps.Add(new MoveStep(
                Steps.Count + 1, part.Name, arm.Name, _time, end, from.Name, to.Name));
            _time = end;
            _ = _usedPlaces.Remove(from.Name);
            _ = _usedPlaces.Add(to.Name);
            return null;
        }
    }
}
