using System.Net;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using LegacySoapMcp.Soap;
using Xunit;

namespace LegacySoapMcp.Tests;

public class WsdlParserTests
{
    [Fact]
    public void Parses_operations_actions_and_endpoint()
    {
        var svc = Fixtures.Service;

        Assert.Equal("GymService", svc.Name);
        Assert.Equal("http://gymsoft.example/", svc.TargetNamespace);
        Assert.Equal(new Uri("http://localhost:5080/GymService.asmx"), svc.Endpoint);
        Assert.Equal(7, svc.Operations.Count);
        Assert.Equal("http://gymsoft.example/BookClass", svc.Find("BookClass")!.SoapAction);
        Assert.Equal("Search members by name or email.", svc.Find("SearchMembers")!.Documentation);
        Assert.Null(svc.Find("GetMember")!.Documentation);
    }

    [Fact]
    public void Reads_parameter_types_and_optionality_in_order()
    {
        var inputs = Fixtures.Service.Find("SearchMembers")!.Inputs;

        Assert.Equal(2, inputs.Count);
        Assert.Equal(new WsdlParam("query", "string", Required: true, IsArray: false), inputs[0]);
        Assert.Equal(new WsdlParam("maxResults", "int", Required: false, IsArray: false), inputs[1]);
    }

    [Fact]
    public void Endpoint_override_wins()
    {
        var svc = WsdlParser.Parse(Fixtures.Wsdl, new Uri("https://legacy.internal/GymService.asmx"));
        Assert.Equal("legacy.internal", svc.Endpoint.Host);
    }

    [Fact]
    public void Rejects_documents_that_are_not_wsdl()
    {
        Assert.Throws<FormatException>(() => WsdlParser.Parse("<html><body>login</body></html>"));
    }
}

public class SoapClientTests
{
    [Fact]
    public void Envelope_keeps_wsdl_parameter_order_and_namespace()
    {
        var op = Fixtures.Service.Find("BookClass")!;
        var env = SoapClient.BuildEnvelope("http://gymsoft.example/", op,
            new JsonObject { ["classId"] = 905, ["memberId"] = 101 });

        XNamespace ns = "http://gymsoft.example/";
        var payload = env.Descendants(ns + "BookClass").Single();
        Assert.Equal(new[] { "memberId", "classId" }, payload.Elements().Select(e => e.Name.LocalName).ToArray());
        Assert.Equal("101", payload.Element(ns + "memberId")!.Value);
    }

    [Fact]
    public async Task Sends_soap_action_and_maps_array_result_to_json()
    {
        var handler = new FakeSoapHandler((_, _) => (HttpStatusCode.OK, Fixtures.SoapResponse("SearchMembers",
            "<Member><Id>101</Id><FullName>Ana Torres</FullName></Member><Member><Id>104</Id><FullName>Ana Lucía Ruiz</FullName></Member>")));
        var client = new SoapClient(new HttpClient(handler), Fixtures.Service);

        var result = await client.CallAsync(Fixtures.Service.Find("SearchMembers")!, new JsonObject { ["query"] = "ana" });

        Assert.Equal("\"http://gymsoft.example/SearchMembers\"", handler.Requests.Single().SoapAction);
        var arr = Assert.IsType<JsonArray>(result);
        Assert.Equal(2, arr.Count);
        Assert.Equal(101, arr[0]!["Id"]!.GetValue<long>());
    }

    [Fact]
    public async Task Single_entity_in_a_result_list_is_still_an_array()
    {
        var handler = new FakeSoapHandler((_, _) => (HttpStatusCode.OK, Fixtures.SoapResponse("SearchMembers",
            "<Member><Id>103</Id><FullName>Carla Mena</FullName></Member>")));
        var client = new SoapClient(new HttpClient(handler), Fixtures.Service);

        var result = await client.CallAsync(Fixtures.Service.Find("SearchMembers")!, new JsonObject { ["query"] = "carla" });

        Assert.Single(Assert.IsType<JsonArray>(result));
    }

    [Fact]
    public async Task Soap_fault_becomes_typed_exception_even_with_http_500()
    {
        var handler = new FakeSoapHandler((_, _) => (HttpStatusCode.InternalServerError, Fixtures.SoapFault("Class is full.")));
        var client = new SoapClient(new HttpClient(handler), Fixtures.Service);

        var ex = await Assert.ThrowsAsync<SoapFaultException>(() =>
            client.CallAsync(Fixtures.Service.Find("BookClass")!, new JsonObject { ["memberId"] = 1, ["classId"] = 2 }));
        Assert.Equal("Class is full.", ex.Message);
    }

    [Fact]
    public void Scalars_become_typed_json_values()
    {
        var json = XmlJson.ToJson(XElement.Parse(
            "<Invoice><Number>INV-1</Number><Amount>39.90</Amount><Paid>false</Paid><Lines>3</Lines></Invoice>"))!;

        Assert.Equal("INV-1", json["Number"]!.GetValue<string>());
        Assert.Equal(39.90m, json["Amount"]!.GetValue<decimal>());
        Assert.False(json["Paid"]!.GetValue<bool>());
        Assert.Equal(3, json["Lines"]!.GetValue<long>());
    }
}
