using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;

namespace Estafet.Scheduler.Plugins.StorageSoap.Tests;

/// <summary>The files in api/storage-soap/. The tests of the robot program use the same ones.
/// </summary>
internal static class Examples
{
    private static readonly string _folder = Path.Combine(AppContext.BaseDirectory, "storage-soap");
    private static readonly XmlSchemaSet _schemas = ReadSchemas();

    public static XNamespace Soap { get; } = "http://schemas.xmlsoap.org/soap/envelope/";

    public static XNamespace Storage { get; } = "urn:estafet:storage:1";

    /// <summary>Returns the text of an example without the spaces between the elements.</summary>
    public static string Read(string example) =>
        XElement.Load(Path.Combine(_folder, $"{example}.xml"))
            .ToString(SaveOptions.DisableFormatting);

    /// <summary>The names of all examples.</summary>
    public static IEnumerable<string> All() => Directory.EnumerateFiles(_folder, "*.xml")
        .Select(file => Path.GetFileNameWithoutExtension(file));

    /// <summary>Compares the message in an envelope with the types in the WSDL.</summary>
    public static void Validate(string envelope)
    {
        XElement message = XElement.Parse(envelope).Element(Soap + "Body")!.Elements().Single();
        XElement typed = message.Name == Soap + "Fault"
            ? message.Element("detail")!.Elements().Single()
            : message;
        // The schema has no rule for an unknown element, so its name must be known.
        Assert.NotNull(
            _schemas.GlobalElements[new XmlQualifiedName(typed.Name.LocalName, typed.Name.NamespaceName)]);
        new XDocument(typed).Validate(_schemas, (_, problem) => Assert.Fail(problem.Message));
    }

    private static XmlSchemaSet ReadSchemas()
    {
        XElement schema = XElement.Load(Path.Combine(_folder, "storage.wsdl"))
            .Descendants(XName.Get("schema", XmlSchema.Namespace))
            .Single();
        XmlSchemaSet schemas = new();
        using XmlReader reader = schema.CreateReader();
        _ = schemas.Add(null, reader);
        schemas.Compile();
        return schemas;
    }
}
