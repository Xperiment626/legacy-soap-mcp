using System.Net;
using System.Text;
using LegacySoapMcp.Soap;

namespace LegacySoapMcp.Tests;

static class Fixtures
{
    public static string Wsdl => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "GymService.wsdl"));

    public static WsdlService Service => WsdlParser.Parse(Wsdl);

    public static string SoapResponse(string op, string resultInnerXml) =>
        $"""
        <?xml version="1.0" encoding="utf-8"?>
        <soap:Envelope xmlns:soap="http://schemas.xmlsoap.org/soap/envelope/">
          <soap:Body>
            <{op}Response xmlns="http://gymsoft.example/"><{op}Result>{resultInnerXml}</{op}Result></{op}Response>
          </soap:Body>
        </soap:Envelope>
        """;

    public static string SoapFault(string message) =>
        $"""
        <soap:Envelope xmlns:soap="http://schemas.xmlsoap.org/soap/envelope/">
          <soap:Body><soap:Fault><faultcode>soap:Server</faultcode><faultstring>{message}</faultstring></soap:Fault></soap:Body>
        </soap:Envelope>
        """;
}

/// <summary>Records requests and replies with a canned SOAP body, so no network is needed.</summary>
sealed class FakeSoapHandler(Func<HttpRequestMessage, string, (HttpStatusCode, string)> reply) : HttpMessageHandler
{
    public List<(string SoapAction, string Body)> Requests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
        var action = request.Headers.TryGetValues("SOAPAction", out var v) ? v.First() : "";
        Requests.Add((action, body));
        var (status, xml) = reply(request, body);
        return new HttpResponseMessage(status) { Content = new StringContent(xml, Encoding.UTF8, "text/xml") };
    }
}
