using System.Reflection;

namespace Estafet.Common;

/// <summary>The version of the product. All programs in the repository have the same version.</summary>
public static class ProductVersion
{
    /// <summary>The version as text, for example "0.1.0".</summary>
    public static string Current { get; } =
        typeof(ProductVersion).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
            .InformationalVersion;
}
