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
        // The step of the transport of each part, and the parts that are on a vehicle.
        Dictionary<string, TransportStep> transports = [];
        HashSet<string> onVehicle = [];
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
                    Arm arm = Assert.Single(run.Arms, arm => arm.Name == move.Device);
                    Assert.Equal(run.PlannedArmMove, move.End - move.Start);
                    // Only a storage robot reaches a cell.
                    Assert.DoesNotContain(
                        run.Places,
                        place => place.Type is PlaceType.Storage
                            && (place.Name == move.From || place.Name == move.To));
                    if (move.From is null)
                    {
                        // The vehicle must be in the area of the arm.
                        Assert.True(onVehicle.Remove(move.Part));
                        Assert.Equal(
                            (TransportTask.Drive, arm.Area),
                            (transports[move.Part].Task, transports[move.Part].EndArea));
                    }
                    else
                    {
                        Assert.Equal(arm.Area, AreaOf(run, move.From));
                        Assert.Equal(move.Part, partIn.GetValueOrDefault(move.From));
                        Assert.True(partIn.Remove(move.From));
                    }

                    if (move.To is null)
                    {
                        Assert.True(onVehicle.Add(move.Part));
                        Assert.Equal(
                            (TransportTask.BringVehicle, arm.Area),
                            (transports[move.Part].Task, transports[move.Part].StartArea));
                    }
                    else
                    {
                        Assert.Equal(arm.Area, AreaOf(run, move.To));
                        Assert.True(partIn.TryAdd(move.To, move.Part), $"{move.To} is not empty.");
                    }

                    break;
                case StorageStep storage:
                    StorageRobot robot = Assert.Single(
                        run.StorageRobots, robot => robot.Name == storage.Device);
                    Assert.Equal(robot.PlannedMove, storage.End - storage.Start);
                    Cell cell = Assert.Single(
                        robot.Cells,
                        cell => cell.Row == storage.Row && cell.Column == storage.Column);
                    Assert.Equal(
                        storage.Task is StorageTask.Store
                            ? (robot.Incoming, cell.Place)
                            : (cell.Place, robot.Outgoing),
                        (storage.From, storage.To));
                    Assert.True(partIn.Remove(storage.From!, out string? stored));
                    Assert.Equal(storage.Part, stored);
                    Assert.True(
                        partIn.TryAdd(storage.To!, storage.Part), $"{storage.To} is not empty.");
                    break;
                case TransportStep transport:
                    Assert.Equal(run.Fleet?.Manager.Name, transport.Device);
                    TransportStep? before = transports.GetValueOrDefault(transport.Part);
                    Assert.Equal(
                        transport.Task switch
                        {
                            TransportTask.Drive => TransportTask.BringVehicle,
                            TransportTask.ReleaseVehicle => TransportTask.Drive,
                            _ => null,
                        },
                        before?.Task is TransportTask.ReleaseVehicle ? null : before?.Task);
                    // The vehicle drives only with the part, and it is free only without it.
                    Assert.Equal(
                        transport.Task is TransportTask.Drive, onVehicle.Contains(transport.Part));
                    transports[transport.Part] = transport;
                    Assert.InRange(
                        transports.Values.Count(
                            other => other.Task is not TransportTask.ReleaseVehicle),
                        0,
                        run.Fleet?.Vehicles.Count ?? 0);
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

    private static string AreaOf(RunFile run, string place) =>
        run.Places.Single(other => other.Name == place).Area;
}
