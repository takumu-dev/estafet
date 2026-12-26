namespace Estafet.Scheduler.Tests;

public sealed class SchedulerProgramTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("estafet-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task A_stop_closes_the_connections_to_the_devices()
    {
        FakeArmPlugin arms = new("arm-grpc", "Ostrimek", "T6");
        FakeMachinePlugin machines = new("inspection", "Okulavo", "S2");
        string ready = Path.Combine(_folder, "ready");
        using CancellationTokenSource stop = new();

        Task<int> program = SchedulerProgram.RunAsync(
            [
                $"--RunFile={Example.RunFilePath}",
                $"--History={_folder}",
                $"--ReadyFile={ready}",
                "--urls=http://127.0.0.1:0",
            ],
            [arms, machines],
            stop.Token);
        await WaitForFileAsync(ready, program);
        FakeDevice[] devices = [.. arms.Devices, .. machines.Devices];
        Assert.Equal([false, false], devices.Select(device => device.IsClosed));
        await stop.CancelAsync();

        Assert.Equal(0, await program.WaitAsync(
            TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.Equal([true, true], devices.Select(device => device.IsClosed));
    }

    private static async Task WaitForFileAsync(string path, Task program)
    {
        while (!File.Exists(path))
        {
            Assert.False(program.IsCompleted, "The program ended too early.");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }
}
