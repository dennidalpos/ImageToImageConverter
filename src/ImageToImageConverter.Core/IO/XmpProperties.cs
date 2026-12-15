using System.Xml;
using System.Xml.Linq;

namespace ImageToImageConverter.Core.IO;

internal enum XmpArrayKind
{
    Bag,
    Seq,
    Alt,
}

/// <summary>Una proprietà XMP di primo livello: un valore di testo oppure un elenco di testi.</summary>
internal sealed record XmpProperty(string Namespace, string Name, XmpArrayKind? ArrayKind, IReadOnlyList<string> Values);

/// <summary>
/// Legge da un pacchetto XMP le proprietà di primo livello che si possono riscrivere una per una:
/// valori di testo (anche come attributi) ed elenchi di testi. Strutture, risorse e qualificatori vengono saltati.
/// </summary>
internal static class XmpProperties
{
    private static readonly XNamespace Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    private static readonly XNamespace Xml = XNamespace.Xml;

    public static List<XmpProperty> Read(byte[] packet)
    {
        var result = new List<XmpProperty>();
        XDocument doc;
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreProcessingInstructions = true,
                IgnoreComments = true,
            };
            using var stream = new MemoryStream(TrimPacket(packet));
            using var reader = XmlReader.Create(stream, settings);
            doc = XDocument.Load(reader);
        }
        catch (XmlException)
        {
            return result;
        }

        foreach (var description in doc.Descendants(Rdf + "Description"))
        {
            foreach (var attribute in description.Attributes())
            {
                if (attribute.IsNamespaceDeclaration || attribute.Name.Namespace == Rdf
                    || attribute.Name.Namespace == XNamespace.None || attribute.Name.Namespace == Xml)
                {
                    continue;
                }
                Add(result, attribute.Name, null, [attribute.Value]);
            }

            foreach (var element in description.Elements())
            {
                if (element.Name.Namespace == XNamespace.None || element.Name.Namespace == Rdf)
                {
                    continue;
                }
                ReadElement(result, element);
            }
        }
        return result;
    }

    private static void ReadElement(List<XmpProperty> result, XElement element)
    {
        // Risorse (rdf:resource), strutture e valori con qualificatori non sono testo semplice.
        if (element.Attributes().Any(a => a.Name.Namespace == Rdf))
        {
            return;
        }

        var children = element.Elements().ToList();
        if (children.Count == 0)
        {
            Add(result, element.Name, null, [element.Value]);
            return;
        }

        if (children.Count != 1 || children[0].Name.Namespace != Rdf)
        {
            return;
        }
        XmpArrayKind? kind = children[0].Name.LocalName switch
        {
            "Bag" => XmpArrayKind.Bag,
            "Seq" => XmpArrayKind.Seq,
            "Alt" => XmpArrayKind.Alt,
            _ => null,
        };
        if (kind == null)
        {
            return;
        }

        var items = children[0].Elements(Rdf + "li").ToList();
        if (items.Count == 0 || items.Any(li => li.HasElements || li.Attributes().Any(a => a.Name.Namespace == Rdf)))
        {
            return;
        }
        Add(result, element.Name, kind, items.Select(li => li.Value).ToList());
    }

    private static void Add(List<XmpProperty> result, XName name, XmpArrayKind? kind, IReadOnlyList<string> values)
    {
        string ns = name.NamespaceName;
        if (ns.Length == 0 || name.LocalName.Length == 0)
        {
            return;
        }
        result.Add(new XmpProperty(ns, name.LocalName, kind, values));
    }

    /// <summary>Il pacchetto può avere spazi o zeri di riempimento dopo l'ultimo elemento.</summary>
    private static byte[] TrimPacket(byte[] packet)
    {
        int end = packet.Length;
        while (end > 0 && (packet[end - 1] == 0 || packet[end - 1] == (byte)' ' || packet[end - 1] == (byte)'\n' || packet[end - 1] == (byte)'\r' || packet[end - 1] == (byte)'\t'))
        {
            end--;
        }
        return end == packet.Length ? packet : packet[..end];
    }
}
