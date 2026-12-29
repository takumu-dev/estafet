using System.Text.Json;
using Estafet.Scheduler.Plugins.Testing;

namespace Estafet.Scheduler.Plugins.Brontavel.Tests;

/// <summary>The ROS 2 arm obeys the standard rules for all plugins.</summary>
public sealed class BrontavelPluginTests : ArmPluginRules<BrontavelPlugin>
{
    [Theory]
    [InlineData("arm_1")]
    [InlineData("/")]
    [InlineData("/arm-1")]
    [InlineData("/1arm")]
    [InlineData("/arm_1/")]
    [InlineData("http://arm-1:50051")]
    public void An_address_that_is_not_a_namespace_is_refused(string address)
    {
        Checked<IArm> arm = new BrontavelPlugin().ConnectArm(
            new DeviceEntry(
                "arm-1", new DeviceProduct("Brontavel", "B6"), address, new JsonElement()),
            new PluginServices(new JumpingClock(), TimeProvider.System));

        Assert.Contains(
            "is not a ROS 2 namespace",
            Assert.IsType<Checked<IArm>.NotValid>(arm).Reason,
            StringComparison.Ordinal);
    }

    protected override Task<TestDevice> StartDeviceAsync()
    {
        Ros.SkipTestWithoutRos();
        return Task.FromResult<TestDevice>(new TestArm());
    }
}
