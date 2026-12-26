using Estafet.Scheduler.Planning;
using Estafet.Scheduler.Runs;

namespace Estafet.Scheduler.Tests;

/// <summary>
/// Follows a plan step by step and checks the rules of the factory. It uses no code of the planner,
/// so that it can find the errors of the planner.
/// </summary>
internal static class PlanRules
{
    public static void Check(RunFile run, IReadOnlyList<PlannedStep> steps)
    {
        var partIn = run.Parts.ToDictionary(part => part.Start, part => part.Name);
        Dictionary<string, TimeSpan> freeAt = [];
        var programs = run.Parts.ToDictionary(part => part.Name, _ => new List<int>());

        Assert.Equal(Enumerable.Range(1, steps.Count), steps.Select(step => step.Number));
        foreach (PlannedStep step in steps)
        {
            // A device and a part do one step at a time.
            foreach (string name in new[] { step.Device, step.Part })
            {
                Assert.True(step.Start >= freeAt.GetValueOrDefault(name), $"{name} is not free.");
                freeAt[name] = step.End;
            }

            switch (step)
            {
                case MoveStep move:
                    Assert.Contains(run.Arms, arm => arm.Name == move.Device);
                    Assert.Equal(run.PlannedArmMove, move.End - move.Start);
                    Assert.Equal(move.Part, partIn.GetValueOrDefault(move.From));
                    Assert.True(partIn.Remove(move.From));
                    Assert.True(partIn.TryAdd(move.To, move.Part), $"{move.To} is not empty.");
                    break;
                case ProcessStep process:
                    Machine machine = Assert.Single(
                        run.Machines, machine => machine.Name == process.Device);
                    Assert.Equal(process.Part, partIn.GetValueOrDefault(machine.Name));
                    ProcessProgram program = Assert.Single(
                        run.Programs,
                        program => program.MachineType == machine.Type
                            && program.Number == process.Program);
                    Assert.Equal(program.Duration, process.End - process.Start);
                    programs[process.Part].Add(process.Program);
                    break;
                default:
                    Assert.Fail($"The step {step} is unknown.");
                    break;
            }
        }

        var places = run.Places.ToDictionary(place => place.Name);
        foreach (Part part in run.Parts)
        {
            Assert.Equal(part.Steps.Select(step => step.Program), programs[part.Name]);
            string end = Assert.Single(partIn, place => place.Value == part.Name).Key;
            Assert.Equal(part.EndType, places[end].Type);
        }
    }
}
