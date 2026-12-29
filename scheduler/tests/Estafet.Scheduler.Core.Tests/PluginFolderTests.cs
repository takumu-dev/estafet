using Estafet.Scheduler.Devices.Installed;
using Estafet.Scheduler.Plugins;

namespace Estafet.Scheduler.Tests;

/// <summary>Each test compiles small plugins and loads them from a folder.</summary>
public sealed class PluginFolderTests : IDisposable
{
    private readonly string _parent = Directory.CreateTempSubdirectory("estafet-").FullName;
    private readonly string _root;
    private readonly PluginCompiler _compiler;

    public PluginFolderTests()
    {
        _root = Directory.CreateDirectory(Path.Combine(_parent, "plugins")).FullName;
        _compiler = new PluginCompiler(_root);
    }

    private static string CurrentVersion =>
        typeof(IDevicePlugin).Assembly.GetName().Version!.ToString(2);

    public void Dispose() => Directory.Delete(_parent, recursive: true);

    [Fact]
    public void A_plugin_in_the_folder_can_be_used()
    {
        _ = _compiler.AddPlugin("acme");

        IDevicePlugin plugin = Assert.Single(Load("acme"));

        Assert.Equal("acme", plugin.Name);
        Assert.Equal(new DeviceProduct("Acme", "Eye 1"), Model(plugin));
    }

    [Fact]
    public void Only_the_plugins_that_the_run_names_are_loaded()
    {
        _ = _compiler.AddPlugin("acme");
        // This one would stop the start.
        _ = Directory.CreateDirectory(Path.Combine(_root, "broken"));

        Assert.Equal("acme", Assert.Single(Load("acme", "ostrimek")).Name);
    }

    [Fact]
    public void Without_the_folder_there_are_no_plugins() =>
        Assert.Empty(Assert.IsType<Checked<IReadOnlyList<IDevicePlugin>>.Valid>(
            new PluginFolder(Path.Combine(_root, "nothing")).Load(["acme"], [])).Value);

    [Fact]
    public void Two_plugins_can_use_different_versions_of_the_same_library()
    {
        const string Code =
            """public static class Protocol { public static string Model => "Eye VERSION"; }""";
        foreach ((string plugin, string version) in (IEnumerable<(string, string)>)
            [("acme", "1.0.0.0"), ("bolt", "2.0.0.0")])
        {
            string library = _compiler.AddLibrary(
                "Protocol", version, Code.Replace("VERSION", version, StringComparison.Ordinal));
            _ = _compiler.AddPlugin(plugin, "Protocol.Model", library: library);
        }

        Assert.Equal(
            ["Eye 1.0.0.0", "Eye 2.0.0.0"],
            Load("bolt", "acme").Select(plugin => Model(plugin).Model));
    }

    [Fact]
    public void A_copy_of_the_interface_in_the_folder_has_no_effect()
    {
        string original = typeof(IDevicePlugin).Assembly.Location;
        string copy = Path.Combine(_parent, Path.GetFileName(original));
        File.Copy(original, copy);
        string folder = _compiler.Add(
            "acme", PluginCompiler.PluginClass("P", "acme", "\"Eye 1\""), copy);
        Assert.True(File.Exists(Path.Combine(folder, Path.GetFileName(original))));

        Assert.Equal("acme", Assert.Single(Load("acme")).Name);
    }

    [Fact]
    public void A_missing_library_stops_the_start_and_not_a_later_order()
    {
        string library = _compiler.AddLibrary(
            "Protocol", "1.0.0.0",
            "public static class Protocol { public static string Model => \"\"; }");
        string folder = _compiler.AddPlugin("acme", "Protocol.Model", library: library);
        File.Delete(Path.Combine(folder, "Protocol.dll"));

        string reason = Fail("acme");

        Assert.StartsWith(
            "The scheduler cannot use the plugin acme: the file Protocol.dll is missing. ",
            reason,
            StringComparison.Ordinal);
    }

    [Fact]
    public void A_damaged_file_list_is_refused_with_one_line()
    {
        string folder = _compiler.AddPlugin("acme");
        File.WriteAllText(Path.Combine(folder, "Test.acme.deps.json"), "{\n\n");

        string reason = Fail("acme");

        Assert.StartsWith(
            "The scheduler cannot use the plugin acme: it cannot be loaded: ",
            reason,
            StringComparison.Ordinal);
        Assert.DoesNotContain('\n', reason);
    }

    [Fact]
    public void A_plugin_for_a_different_version_of_the_interface_is_refused()
    {
        string old = _compiler.AddLibrary(
            "Estafet.Scheduler.Plugins", "0.1.0.0", "public interface IOldPlugin;");
        _ = _compiler.Add("acme", "public sealed class OldPlugin : IOldPlugin;", old);

        Assert.Equal(
            "The scheduler cannot use the plugin acme: Test.acme.dll was built for the version 0.1 "
            + $"of the plugin interface, and this scheduler has the version {CurrentVersion}.",
            Fail("acme"));
    }

    [Theory]
    [InlineData("0.7", "0.7", true)]
    [InlineData("0.7", "0.6", false)]
    [InlineData("0.7", "0.8", false)]
    [InlineData("1.4", "0.7", false)]
    [InlineData("1.4", "1.3", true)]
    [InlineData("1.4", "1.4", true)]
    [InlineData("1.4", "1.5", false)]
    [InlineData("2.0", "1.0", false)]
    public void The_version_of_the_interface_says_if_a_plugin_fits(
        string current, string plugin, bool fits) =>
        Assert.Equal(fits, InterfaceVersion.Permits(new Version(current), new Version(plugin)));

    [Fact]
    public void A_plugin_with_the_name_of_a_part_of_the_scheduler_is_refused()
    {
        _ = _compiler.AddPlugin("acme");

        Assert.Equal(
            "There are two plugins with the name acme: one is a part of the scheduler, and one is "
            + "in the plugin folder.",
            Fail(new FakeArmPlugin("acme"), "acme"));
    }

    [Fact]
    public void The_folder_and_the_plugin_have_the_same_name()
    {
        _ = _compiler.Add(
            "acme", PluginCompiler.PluginClass("P", "bolt", "\"Eye 1\""),
            typeof(IDevicePlugin).Assembly.Location);

        Assert.Equal(
            "The scheduler cannot use the plugin acme: it has the name bolt, and its folder must "
            + "have the same name.",
            Fail("acme"));
    }

    [Fact]
    public void A_folder_has_only_one_plugin()
    {
        string code = PluginCompiler.PluginClass("One", "acme", "\"Eye 1\"");
        string second = code[code.IndexOf("public sealed", StringComparison.Ordinal)..]
            .Replace("class One", "class Two", StringComparison.Ordinal);
        _ = _compiler.Add("acme", code + second, typeof(IDevicePlugin).Assembly.Location);

        Assert.Equal(
            "The scheduler cannot use the plugin acme: Test.acme.dll has 2 public classes that "
            + "implement a plugin interface, and not one.",
            Fail("acme"));
    }

    [Fact]
    public void An_empty_folder_is_refused()
    {
        _ = Directory.CreateDirectory(Path.Combine(_root, "acme"));

        Assert.StartsWith(
            "The scheduler cannot use the plugin acme: its folder has 0 files with the end .deps.json, and not one.",
            Fail("acme"),
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("public P() => throw new InvalidOperationException(\"No\\nlicense.\");",
        "it does not start: No license.")]
    [InlineData("static P() => throw new InvalidOperationException(\"No license.\");",
        "it does not start: The type initializer for 'P' threw an exception.")]
    [InlineData("public P(int number) { }",
        "the class P has no public constructor without parameters.")]
    public void An_error_at_the_start_of_a_plugin_is_shown(string constructor, string problem)
    {
        string code = PluginCompiler.PluginClass("P", "acme", "\"Eye 1\"").Replace(
            "public string Name", constructor + " public string Name", StringComparison.Ordinal);
        _ = _compiler.Add("acme", code, typeof(IDevicePlugin).Assembly.Location);

        Assert.Equal($"The scheduler cannot use the plugin acme: {problem}", Fail("acme"));
    }

    [Fact]
    public void A_file_that_cannot_be_opened_stops_the_start_with_the_reason()
    {
        string folder = _compiler.AddPlugin("acme");
        string link = Path.Combine(folder, "Protocol.dll");
        _ = File.CreateSymbolicLink(link, Path.Combine(_parent, "nothing.dll"));

        string reason = Fail("acme");

        Assert.StartsWith(
            "The scheduler cannot use the plugin acme: it cannot be loaded: ",
            reason,
            StringComparison.Ordinal);
        Assert.Contains("Protocol.dll", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_that_is_no_library_is_refused()
    {
        string folder = _compiler.AddPlugin("acme");
        File.WriteAllText(Path.Combine(folder, "Test.acme.dll"), "This is no library.");

        Assert.StartsWith(
            "The scheduler cannot use the plugin acme: it cannot be loaded: ",
            Fail("acme"),
            StringComparison.Ordinal);
    }

    private static DeviceProduct Model(IDevicePlugin plugin) =>
        Assert.Single(Assert.IsType<IMachinePlugin>(plugin, exactMatch: false).Machines);

    private IReadOnlyList<IDevicePlugin> Load(params string[] names) =>
        Assert.IsType<Checked<IReadOnlyList<IDevicePlugin>>.Valid>(
            new PluginFolder(_root).Load(names, [])).Value;

    private string Fail(string name) => Fail(new FakeArmPlugin(), name);

    private string Fail(IDevicePlugin builtIn, string name) =>
        Assert.IsType<Checked<IReadOnlyList<IDevicePlugin>>.NotValid>(
            new PluginFolder(_root).Load([name], [builtIn])).Reason;
}
