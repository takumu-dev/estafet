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
        Arm arm = Assert.Single(run.Arms);
        Assert.Equal(
            ("arm-2", "inspection", "arm-grpc", "Ostrimek", "T6", "http://arm-2:50051", "{}"),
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

    [Theory]
    [InlineData("\"plugin\": \"arm-grpc\",", "", "plugin")]
    [InlineData("\"end_type\": \"waiting\"", "\"end_type\": \"moon\"", "$.parts[0].end_type")]
    [InlineData("\"run\": \"20261226-120000-example\",", "", "run")]
    [InlineData("{", "[", "$")]
    public void A_wrong_file_gives_the_position_of_the_problem(
        string old, string changed, string position)
    {
        string text = File.ReadAllText(Example.RunFilePath);
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, text.Replace(old, changed, StringComparison.Ordinal));

            Checked<RunFile> result = RunFileReader.Read(path);

            Assert.Contains(
                position,
                Assert.IsType<Checked<RunFile>.NotValid>(result).Reason,
                StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_missing_file_gives_a_problem() =>
        _ = Assert.IsType<Checked<RunFile>.NotValid>(RunFileReader.Read("/nothing/run.json"));
}
