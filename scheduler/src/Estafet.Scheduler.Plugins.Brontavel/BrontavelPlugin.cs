using System.Text.RegularExpressions;
using Rcl;

namespace Estafet.Scheduler.Plugins.Brontavel;

/// <summary>The plugin for the devices of Brontavel. The arm B6 has the API in
/// api/arm-ros2/README.md, and no settings. Its address is the ROS 2 namespace of the arm, for example "/arm_1".</summary>
public sealed partial class BrontavelPlugin : IArmPlugin
{
    /// <inheritdoc/>
    public string Name => "brontavel";

    /// <inheritdoc/>
    public IReadOnlyList<DeviceProduct> Arms { get; } =
        [new DeviceProduct("Brontavel", "B6")];

    /// <inheritdoc/>
    public Checked<IArm> ConnectArm(DeviceEntry device, PluginServices services)
    {
        if (!Namespace.IsMatch(device.Address))
        {
            return new Checked<IArm>.NotValid(
                $"The address \"{device.Address}\" is not a ROS 2 namespace, for example /arm_1.");
        }

        return PluginSettings.Read<NoSettings>(device.Settings).AndThen<IArm>(_ =>
            // The library of ROS 2 stops with an exception that does not show the cause.
            RosEnvironment.IsLyrical
#pragma warning disable CA2000 // The scheduler gets the arm, and disposes it.
                ? new Checked<IArm>.Valid(new RosArm(
                    device.Name,
                    device.Address,
                    services.RealTime,
                    services.Clock))
#pragma warning restore CA2000
                : new Checked<IArm>.NotValid("This computer does not have ROS 2 Lyrical."));
    }

    [GeneratedRegex("^(/[A-Za-z_][A-Za-z0-9_]*)+$")]
    private static partial Regex Namespace { get; }
}
