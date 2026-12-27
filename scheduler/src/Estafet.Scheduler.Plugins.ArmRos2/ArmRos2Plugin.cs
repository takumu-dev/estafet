using System.Text.RegularExpressions;
using Rcl;

namespace Estafet.Scheduler.Plugins.ArmRos2;

/// <summary>The plugin for arms with the API in api/arm-ros2/README.md. The address is the ROS 2
/// namespace of the arm, for example "/arm_1". The plugin has no settings.</summary>
public sealed partial class ArmRos2Plugin : IArmPlugin
{
    /// <inheritdoc/>
    public string Name => "arm-ros2";

    /// <inheritdoc/>
    public IReadOnlyList<DeviceProduct> Products { get; } =
        [new DeviceProduct("Brontavel", "B6")];

    /// <inheritdoc/>
    public Checked<IArm> Connect(DeviceEntry device, PluginServices services)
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
