using Estafet.Scheduler.Runs;

namespace Estafet.Scheduler.Tests;

public sealed class RunFileReaderTests
{
    [Fact]
    public void The_example_of_the_definition_can_be_read()
    {
        RunFile run = Assert.IsType<RunFileResult.Valid>(RunFileReader.Read(Example.RunFilePath)).Run;

        Assert.Equal(("20261226-120000-example", 1), (run.Run, run.Seed));
        Assert.Equal(TimeSpan.FromSeconds(17), run.PlannedArmMove);
        Assert.Equal([new Arm("arm-2", "inspection", ArmApi.Grpc)], run.Arms);
        Assert.Equal(
            [new ProcessProgram(MachineType.Inspection, 1, TimeSpan.FromSeconds(20))],
            run.Programs);
        Part part = Assert.Single(run.Parts);
        Assert.Equal(("B1", "waiting-1", PlaceType.Waiting), (part.Name, part.Start, part.EndType));
        Assert.Equal([new RouteStep(MachineType.Inspection, 1)], part.Steps);
    }

    [Theory]
    [InlineData("\"api\": \"grpc\"", "\"api\": \"magic\"", "$.arms[0].api")]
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

            RunFileResult result = RunFileReader.Read(path);

            Assert.Contains(
                position,
                Assert.IsType<RunFileResult.NotValid>(result).Reason,
                StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_missing_file_gives_a_problem() =>
        _ = Assert.IsType<RunFileResult.NotValid>(RunFileReader.Read("/nothing/run.json"));
}
