using Estafet.Scheduler.Plugins.Testing;

namespace Estafet.Scheduler.Plugins.CncOpcUa.Tests;

/// <summary>The CNC obeys the standard rules for all plugins.</summary>
public sealed class CncOpcUaPluginTests : MachinePluginRules<CncOpcUaPlugin>
{
    protected override async Task<TestDevice> StartDeviceAsync() => await TestCnc.StartAsync();
}
