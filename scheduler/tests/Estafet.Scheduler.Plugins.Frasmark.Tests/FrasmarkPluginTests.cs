using Estafet.Scheduler.Plugins.Testing;

namespace Estafet.Scheduler.Plugins.Frasmark.Tests;

/// <summary>The CNC obeys the standard rules for all plugins.</summary>
public sealed class FrasmarkPluginTests : MachinePluginRules<FrasmarkPlugin>
{
    protected override async Task<TestDevice> StartDeviceAsync() => await TestCnc.StartAsync();
}
