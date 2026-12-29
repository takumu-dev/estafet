using System.Text.Json;
using System.Text.Json.Nodes;
using Estafet.Scheduler.Plugins;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;

namespace Estafet.Scheduler.Tests;

/// <summary>Makes folders with plugins, as "dotnet publish" does.</summary>
/// <param name="root">The folder with all plugins.</param>
internal sealed class PluginCompiler(string root)
{
    private static readonly string _interface = typeof(IDevicePlugin).Assembly.Location;

    private static readonly IReadOnlyList<MetadataReference> _platform =
    [
        .. ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "")
            .Split(Path.PathSeparator)
            .Where(file => Path.GetFileName(file).StartsWith("System.", StringComparison.Ordinal))
            .Select(file => MetadataReference.CreateFromFile(file)),
    ];

    /// <summary>Compiles a machine plugin whose model is the C# expression.</summary>
    public string AddPlugin(
        string name, string model = "\"Eye 1\"", string? library = null) =>
        Add(
            name,
            PluginClass("TestPlugin", name, model),
            library is null ? [_interface] : [_interface, library]);

    /// <summary>Compiles a plugin with any code.</summary>
    /// <param name="folder">The name of the folder.</param>
    /// <param name="code">The code.</param>
    /// <param name="references">The assemblies that the plugin uses. The folder gets a copy of each
    /// one, except the interface.</param>
    /// <returns>The folder of the plugin.</returns>
    public string Add(string folder, string code, params string[] references)
    {
        string path = Directory.CreateDirectory(Path.Combine(root, folder)).FullName;
        string assembly = $"Test.{folder}";
        Compile(Path.Combine(path, assembly + ".dll"), code, references);
        string[] libraries = [.. references.Where(file => file != _interface)];
        foreach (string library in libraries)
        {
            File.Copy(library, Path.Combine(path, Path.GetFileName(library)));
        }

        File.WriteAllText(
            Path.Combine(path, assembly + ".deps.json"), Dependencies(assembly, libraries));
        return path;
    }

    /// <summary>Compiles a library, or a different version of the plugin interface.</summary>
    /// <returns>The path of its file.</returns>
    public string AddLibrary(string name, string version, string code)
    {
        string folder = Directory.CreateDirectory(
            Path.Combine(root, "..", "libraries", version)).FullName;
        string file = Path.Combine(folder, name + ".dll");
        Compile(
            file, $"[assembly: System.Reflection.AssemblyVersion(\"{version}\")]\n{code}", []);
        return file;
    }

    public static string PluginClass(string className, string name, string model) =>
        $$"""
        using System;
        using System.Collections.Generic;
        using Estafet.Scheduler.Plugins;

        public sealed class {{className}} : IMachinePlugin
        {
            public string Name => "{{name}}";

            public IReadOnlyList<DeviceProduct> Machines => [new("Acme", {{model}})];

            public Checked<IMachine> ConnectMachine(DeviceEntry device, PluginServices services) =>
                new Checked<IMachine>.NotValid("This plugin is only for the tests.");
        }
        """;

    private static void Compile(string file, string code, IEnumerable<string> references)
    {
        EmitResult result = CSharpCompilation.Create(
            Path.GetFileNameWithoutExtension(file),
            [CSharpSyntaxTree.ParseText(code)],
            [.. _platform, .. references.Select(path => MetadataReference.CreateFromFile(path))],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)).Emit(file);
        Assert.True(result.Success, string.Join('\n', result.Diagnostics));
    }

    /// <summary>The file that tells .NET where the libraries of an assembly are.</summary>
    private static string Dependencies(string assembly, IEnumerable<string> libraries)
    {
        const string Target = ".NETCoreApp,Version=v10.0";
        string[] names = [assembly, .. libraries.Select(Path.GetFileNameWithoutExtension)!];
        return JsonSerializer.Serialize(new JsonObject
        {
            ["runtimeTarget"] = new JsonObject { ["name"] = Target },
            ["targets"] = new JsonObject
            {
                [Target] = new JsonObject(names.Select(name => KeyValuePair.Create(
                    $"{name}/1.0.0",
                    (JsonNode?)new JsonObject
                    {
                        ["runtime"] = new JsonObject { [name + ".dll"] = new JsonObject() },
                    }))),
            },
            ["libraries"] = new JsonObject(names.Select(name => KeyValuePair.Create(
                $"{name}/1.0.0",
                (JsonNode?)new JsonObject
                {
                    ["type"] = "project",
                    ["serviceable"] = false,
                    ["sha512"] = "",
                }))),
        });
    }
}
