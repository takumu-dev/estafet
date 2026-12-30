using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.Runs;

namespace Estafet.Scheduler.Tests;

public sealed class RunFileReaderTests
{
    [Fact]
    public void The_example_of_the_definition_can_be_read()
    {
        RunFile run = Assert.IsType<Checked<RunFile>.Valid>(
            RunFileReader.Read(Example.RunFilePath)).Value;

        Assert.Equal(("20261226-120000-example", 1), (run.Run, run.Seed));
        Assert.Equal(TimeSpan.FromSeconds(17), run.PlannedArmMove);
        Assert.Equal(TimeSpan.FromMinutes(10), run.LongestDelay);
        Arm arm = Assert.Single(run.Arms);
        Assert.Equal(
            ("arm-2", "inspection", "ostrimek", "Ostrimek", "T6", "http://arm-2:50051", "{}"),
            (arm.Name, arm.Area, arm.Plugin, arm.Vendor, arm.Model, arm.Address,
                arm.Settings.GetRawText()));
        Assert.Equal(["B"], arm.AcceptedTypes);
        Machine machine = Assert.Single(run.Machines);
        Assert.Equal(("inspection-1", "inspection"), (machine.Name, machine.Type));
        Assert.Equal(1, machine.Settings.GetProperty("ask_interval").GetInt32());
        Assert.Equal(
            [new ProcessProgram("inspection", 1, TimeSpan.FromSeconds(20))],
            run.Programs);
        Part part = Assert.Single(run.Parts);
        Assert.Equal(("B1", "waiting-1", PlaceType.Waiting), (part.Name, part.Start, part.EndType));
        Assert.Equal([new RouteStep("inspection", 1)], part.Steps);
    }

    [Fact]
    public void The_example_with_vehicles_can_be_read()
    {
        RunFile run = Assert.IsType<Checked<RunFile>.Valid>(
            RunFileReader.Read(Example.RunFileWithVehiclesPath)).Value;

        Assert.NotNull(run.Fleet);
        Assert.Equal(
            ("fleet-1", "trolvanti", "Trolvanti", "Fleet"),
            (run.Fleet.Manager.Name, run.Fleet.Manager.Plugin, run.Fleet.Manager.Vendor,
                run.Fleet.Manager.Model));
        Assert.Contains(run.Fleet.Manager, run.Devices);
        Assert.Equal(
            ["vehicle-1", "vehicle-2"], run.Fleet.Vehicles.Select(vehicle => vehicle.Name));
        Assert.All(run.Fleet.Vehicles, vehicle => Assert.Contains(
            run.Places, place => place.Name == vehicle.Start && place.Type is PlaceType.Dock));
        Assert.All(run.Fleet.PlannedTransports, trip => Assert.True(trip.Duration > TimeSpan.Zero));
        Assert.Equal(2, run.Fleet.PlannedTransports.Count);
    }

    [Fact]
    public void The_example_with_a_storage_robot_can_be_read()
    {
        RunFile run = Assert.IsType<Checked<RunFile>.Valid>(
            RunFileReader.Read(Example.RunFileWithStoragePath)).Value;

        StorageRobot robot = Assert.Single(run.StorageRobots);
        Assert.Equal(
            ("storage-robot-1", "Stavrack", "H20", "storage-in", "storage-out"),
            (robot.Name, robot.Vendor, robot.Model, robot.Incoming, robot.Outgoing));
        Assert.Equal(TimeSpan.FromSeconds(14), robot.PlannedMove);
        Assert.Equal(new Cell("storage-2-3", 2, 3), robot.Cells[^1]);
        Assert.Contains(robot, run.Devices);
        Assert.Contains(
            new Place("storage-2-3", "inspection", PlaceType.Storage, 2.91, 0.16, 0.52), run.Places);
        Assert.Equal(PlaceType.Storage, run.Parts[0].EndType);
    }

    [Fact]
    public void The_time_limits_can_be_read()
    {
        RunFile run = Assert.IsType<Checked<RunFile>.Valid>(
            RunFileReader.Read(Example.RunFileWithTwelvePartsPath)).Value;

        Assert.Equal(
            [new TimeLimit("cnc", "wash", TimeSpan.FromMinutes(8), TimeSpan.FromMinutes(10))],
            run.TimeLimits);
    }

    [Fact]
    public void A_part_can_arrive_during_the_run()
    {
        Assert.Null(ReadChanged("\"arrival\": null", "\"arrival\": null").Parts[0].Arrival);

        RunFile run = ReadChanged("\"arrival\": null", "\"arrival\": 12.5");

        Assert.Equal(TimeSpan.FromSeconds(12.5), run.Parts[0].Arrival);
    }

    [Fact]
    public void A_part_can_be_a_spare_part()
    {
        Assert.False(ReadChanged("\"arrival\": null", "\"arrival\": null").Parts[0].IsSpare);

        RunFile run = ReadChanged("\"arrival\": null", "\"arrival\": null, \"is_spare\": true");

        Assert.True(run.Parts[0].IsSpare);
    }

    [Fact]
    public void A_place_can_be_for_the_rejected_parts()
    {
        RunFile run = ReadChanged("\"type\": \"waiting\"", "\"type\": \"reject\"");

        Assert.Contains(run.Places, place => place.Type == PlaceType.Reject);
    }

    [Fact]
    public void A_run_file_without_vehicles_has_no_fleet() => Assert.Null(
        Assert.IsType<Checked<RunFile>.Valid>(RunFileReader.Read(Example.RunFilePath)).Value.Fleet);

    [Theory]
    [InlineData("\"plugin\": \"ostrimek\",", "", "plugin")]
    [InlineData("\"longest_delay\": 600,", "", "longest_delay")]
    [InlineData("\"end_type\": \"waiting\"", "\"end_type\": \"moon\"", "$.parts[0].end_type")]
    [InlineData("\"run\": \"20261226-120000-example\",", "", "run")]
    [InlineData("{", "[", "$")]
    public void A_wrong_file_gives_the_position_of_the_problem(
        string old, string changed, string position)
    {
        Checked<RunFile> result = ReadWith(old, changed);

        Assert.Contains(
            position,
            Assert.IsType<Checked<RunFile>.NotValid>(result).Reason,
            StringComparison.Ordinal);
    }

    [Fact]
    public void A_missing_file_gives_a_problem() =>
        _ = Assert.IsType<Checked<RunFile>.NotValid>(RunFileReader.Read("/nothing/run.json"));

    private static RunFile ReadChanged(string old, string changed) =>
        Assert.IsType<Checked<RunFile>.Valid>(ReadWith(old, changed)).Value;

    private static Checked<RunFile> ReadWith(string old, string changed)
    {
        string text = File.ReadAllText(Example.RunFilePath);
        Assert.Contains(old, text, StringComparison.Ordinal);
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, text.Replace(old, changed, StringComparison.Ordinal));
            return RunFileReader.Read(path);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
