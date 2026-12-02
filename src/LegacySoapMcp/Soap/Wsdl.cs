using System.Xml.Linq;

namespace LegacySoapMcp.Soap;

/// <summary>One input parameter of a SOAP operation, taken from the WSDL schema.</summary>
public sealed record WsdlParam(string Name, string XsdType, bool Required, bool IsArray);

/// <summary>A document/literal SOAP operation described by the WSDL.</summary>
public sealed record WsdlOperation(
    string Name,
    string SoapAction,
    string? Documentation,
    IReadOnlyList<WsdlParam> Inputs);

/// <summary>Everything the bridge needs to know about a SOAP service.</summary>
public sealed record WsdlService(
    string Name,
    string TargetNamespace,
    Uri Endpoint,
    IReadOnlyList<WsdlOperation> Operations)
{
    public WsdlOperation? Find(string name) =>
        Operations.FirstOrDefault(o => string.Equals(o.Name, name, StringComparison.Ordinal));
}

/// <summary>
/// Reads the subset of WSDL 1.1 that ASMX services emit (SOAP 1.1, document/literal, wrapped).
/// It is deliberately small: parse what we need, fail loudly on what we don't support.
/// </summary>
public static class WsdlParser
{
    static readonly XNamespace W = "http://schemas.xmlsoap.org/wsdl/";
    static readonly XNamespace Xs = "http://www.w3.org/2001/XMLSchema";
    static readonly XNamespace Soap = "http://schemas.xmlsoap.org/wsdl/soap/";

    public static WsdlService Parse(string wsdlXml, Uri? endpointOverride = null)
    {
        var doc = XDocument.Parse(wsdlXml);
        var defs = doc.Root ?? throw new FormatException("Empty WSDL document.");
        if (defs.Name != W + "definitions")
            throw new FormatException("Root element is not wsdl:definitions.");

        var tns = (string?)defs.Attribute("targetNamespace") ?? "";

        // Top-level schema elements: wrapper element name -> its child parameters.
        var elements = defs.Descendants(Xs + "schema")
            .Elements(Xs + "element")
            .Where(e => e.Attribute("name") is not null)
            .ToDictionary(e => (string)e.Attribute("name")!, ReadSequence);

        // message name -> element name of its single "parameters" part.
        var messages = defs.Elements(W + "message").ToDictionary(
            m => (string)m.Attribute("name")!,
            m => LocalName((string?)m.Element(W + "part")?.Attribute("element")));

        // binding operation name -> SOAPAction (first SOAP 1.1 binding wins).
        var soapActions = defs.Elements(W + "binding")
            .Where(b => b.Element(Soap + "binding") is not null)
            .Take(1)
            .SelectMany(b => b.Elements(W + "operation"))
            .ToDictionary(
                o => (string)o.Attribute("name")!,
                o => (string?)o.Element(Soap + "operation")?.Attribute("soapAction") ?? "");

        var portType = defs.Elements(W + "portType").FirstOrDefault()
            ?? throw new FormatException("WSDL has no portType.");

        var operations = new List<WsdlOperation>();
        foreach (var op in portType.Elements(W + "operation"))
        {
            var name = (string)op.Attribute("name")!;
            var inputMsg = LocalName((string?)op.Element(W + "input")?.Attribute("message"));
            var inputs = inputMsg is not null
                         && messages.TryGetValue(inputMsg, out var elementName)
                         && elementName is not null
                         && elements.TryGetValue(elementName, out var ps)
                ? ps
                : [];
            var docText = op.Element(W + "documentation")?.Value.Trim();
            operations.Add(new WsdlOperation(
                name,
                soapActions.GetValueOrDefault(name, $"{tns.TrimEnd('/')}/{name}"),
                string.IsNullOrWhiteSpace(docText) ? null : docText,
                inputs));
        }

        var service = defs.Element(W + "service");
        var address = (string?)service?.Descendants(Soap + "address").FirstOrDefault()?.Attribute("location");
        var endpoint = endpointOverride
            ?? (address is not null ? new Uri(address) : throw new FormatException("WSDL has no soap:address and no endpoint override was given."));

        return new WsdlService((string?)service?.Attribute("name") ?? "SoapService", tns, endpoint, operations);
    }

    static IReadOnlyList<WsdlParam> ReadSequence(XElement element) =>
        element.Element(Xs + "complexType")?.Element(Xs + "sequence")?.Elements(Xs + "element")
            .Select(p => new WsdlParam(
                (string)p.Attribute("name")!,
                LocalName((string?)p.Attribute("type")) ?? "string",
                Required: (string?)p.Attribute("minOccurs") != "0",
                IsArray: (string?)p.Attribute("maxOccurs") is { } max && max != "1"))
            .ToList()
        ?? [];

    static string? LocalName(string? qname) =>
        qname is null ? null : qname.Contains(':') ? qname[(qname.IndexOf(':') + 1)..] : qname;
}
