using Estafet.Scheduler.GrpcConnections;

namespace Acme.Device;

/// <summary>Shows the state of the machine during the full run. A machine without a program has a red
/// light.</summary>
internal sealed partial class SignalLight(
    MachineHardware hardware, Inspections inspections, ILogger<SignalLight> logger)
    : BackgroundService
{
    private static readonly TimeSpan _pause = TimeSpan.FromSeconds(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (true)
        {
            try
            {
                await hardware.ShowStateAsync(() => inspections.IsBusy, stoppingToken);
            }
            catch (Exception error) when (GrpcConnection.IsProblem(error, stoppingToken))
            {
                LogNoConnection(GrpcConnection.ReasonOf(error));
            }

            await Task.Delay(_pause, stoppingToken);
        }
    }

    [LoggerMessage(LogLevel.Warning, "The machine cannot show its state: {Reason}")]
    private partial void LogNoConnection(string reason);
}
