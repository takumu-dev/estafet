namespace Estafet.Scheduler.Plugins.Inspection;

/// <summary>
/// The plugin for inspection machines with the API in api/inspection/openapi.yaml.
/// <see cref="InspectionSettings"/> has its settings.
/// </summary>
public sealed class InspectionPlugin : IMachinePlugin
{
    private static readonly TimeSpan _requestLimit = TimeSpan.FromSeconds(5);

    /// <inheritdoc/>
    public string Name => "inspection";

    /// <inheritdoc/>
    public IReadOnlyList<DeviceProduct> Products { get; } =
        [new DeviceProduct("Okulavo", "S2")];

    /// <inheritdoc/>
    public Checked<IMachine> Connect(DeviceEntry device, PluginServices services) =>
        WebAddress.Read(device.Address).AndThen(address =>
            PluginSettings.Read<InspectionSettings>(device.Settings).AndThen<IMachine>(settings =>
                settings.AskInterval > TimeSpan.Zero
#pragma warning disable CA2000 // The scheduler gets the machine, and disposes it.
                    ? new Checked<IMachine>.Valid(new RestInspectionMachine(
                        device.Name,
                        new HttpClient { BaseAddress = address, Timeout = _requestLimit },
                        new ConnectionKeeper(services.RealTime),
                        services.Clock,
                        settings.AskInterval))
#pragma warning restore CA2000
                    : new Checked<IMachine>.NotValid(
                        "The setting ask_interval is not above 0.")));
}
