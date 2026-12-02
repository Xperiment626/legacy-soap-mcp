using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace LegacySoapMcp.Soap;

public sealed class SoapFaultException(string code, string message) : Exception(message)
{
    public string FaultCode { get; } = code;
}

/// <summary>
/// Calls document/literal SOAP 1.1 operations and turns the XML result into JSON
/// that an LLM can read without having to understand SOAP.
/// </summary>
public sealed class SoapClient(HttpClient http, WsdlService service)
{
    static readonly XNamespace Env = "http://schemas.xmlsoap.org/soap/envelope/";

    public WsdlService Service => service;

    public async Task<JsonNode?> CallAsync(WsdlOperation op, JsonObject args, CancellationToken ct = default)
    {
        var envelope = BuildEnvelope(service.TargetNamespace, op, args);
        using var request = new HttpRequestMessage(HttpMethod.Post, service.Endpoint)
        {
            Content = new StringContent(envelope.ToString(SaveOptions.DisableFormatting), Encoding.UTF8, "text/xml"),
        };
        request.Headers.TryAddWithoutValidation("SOAPAction", $"\"{op.SoapAction}\"");
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("text/xml") { CharSet = "utf-8" };

        using var response = await http.SendAsync(request, ct);
        var body = await response.Content.ReadAsStringAsync(ct);

        XDocument xml;
        try { xml = XDocument.Parse(body); }
        catch (System.Xml.XmlException)
        {
            response.EnsureSuccessStatusCode();
            throw new InvalidOperationException("The service returned a non-XML response.");
        }

        var soapBody = xml.Root?.Element(Env + "Body")
            ?? throw new InvalidOperationException("Response has no SOAP Body.");

        if (soapBody.Element(Env + "Fault") is { } fault)
            throw new SoapFaultException(
                (string?)fault.Element("faultcode") ?? "soap:Server",
                (string?)fault.Element("faultstring") ?? "Unknown SOAP fault");

        response.EnsureSuccessStatusCode();

        // Wrapped style: <OpResponse><OpResult>...</OpResult></OpResponse>
        var wrapper = soapBody.Elements().FirstOrDefault();
        var result = wrapper?.Elements().FirstOrDefault();
        return result is null ? null : XmlJson.ToJson(result);
    }

    public static XDocument BuildEnvelope(string targetNamespace, WsdlOperation op, JsonObject args)
    {
        XNamespace ns = targetNamespace;
        var payload = new XElement(ns + op.Name);
        // Keep WSDL order: some legacy services are strict about sequence order.
        foreach (var p in op.Inputs)
        {
            if (!args.TryGetPropertyValue(p.Name, out var value) || value is null) continue;
            if (p.IsArray && value is JsonArray arr)
                foreach (var item in arr) payload.Add(new XElement(ns + p.Name, ToXmlText(item)));
            else
                payload.Add(new XElement(ns + p.Name, ToXmlText(value)));
        }

        return new XDocument(
            new XElement(Env + "Envelope",
                new XAttribute(XNamespace.Xmlns + "soap", Env.NamespaceName),
                new XElement(Env + "Body", payload)));
    }

    static string ToXmlText(JsonNode? node) => node?.GetValueKind() switch
    {
        null or JsonValueKind.Null => "",
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.String => node.GetValue<string>(),
        JsonValueKind.Number => node.ToJsonString(),
        _ => node.ToJsonString(),
    };
}

/// <summary>Converts SOAP result XML into plain JSON.</summary>
public static class XmlJson
{
    public static JsonNode? ToJson(XElement element)
    {
        if (element.Attribute(XName.Get("nil", "http://www.w3.org/2001/XMLSchema-instance")) is { Value: "true" })
            return null;

        var children = element.Elements().ToList();
        if (children.Count == 0) return Scalar(element.Value);

        // ASMX arrays come back as <ArrayOfX><X/>...</ArrayOfX> or as repeated child names.
        // A single <Member> (an element with its own fields) inside <SearchMembersResult> is a list of one.
        var names = children.Select(c => c.Name.LocalName).Distinct().ToList();
        var looksLikeArray = names.Count == 1
            && (children.Count > 1 || element.Name.LocalName.StartsWith("ArrayOf", StringComparison.Ordinal)
                || element.Name.LocalName.EndsWith("Result", StringComparison.Ordinal) && children[0].HasElements);
        if (looksLikeArray)
            return new JsonArray(children.Select(ToJson).ToArray());

        var obj = new JsonObject();
        foreach (var c in children) obj[c.Name.LocalName] = ToJson(c);
        return obj;
    }

    static JsonNode? Scalar(string text)
    {
        if (bool.TryParse(text, out var b)) return JsonValue.Create(b);
        if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l)) return JsonValue.Create(l);
        if (decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) && text.Contains('.'))
            return JsonValue.Create(d);
        return JsonValue.Create(text);
    }
}
