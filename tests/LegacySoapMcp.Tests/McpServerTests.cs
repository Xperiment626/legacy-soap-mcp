using System.Net;
using System.Text.Json.Nodes;
using LegacySoapMcp.Mcp;
using LegacySoapMcp.Soap;
using Xunit;

namespace LegacySoapMcp.Tests;

public class ToolCatalogTests
{
    [Fact]
    public void Generates_snake_case_tools_and_classifies_writes()
    {
        var catalog = new ToolCatalog(Fixtures.Service);

        Assert.Equal(7, catalog.Tools.Count);
        Assert.True(catalog.Get("book_class")!.IsWrite);
        Assert.True(catalog.Get("cancel_booking")!.IsWrite);
        Assert.False(catalog.Get("get_membership_status")!.IsWrite);
        Assert.False(catalog.Get("list_classes")!.IsWrite);
    }

    [Fact]
    public void Schema_maps_xsd_types_and_required_fields()
    {
        var schema = new ToolCatalog(Fixtures.Service).Get("get_invoices")!.InputSchema;

        Assert.Equal("integer", schema["properties"]!["memberId"]!["type"]!.GetValue<string>());
        Assert.Equal("boolean", schema["properties"]!["onlyUnpaid"]!["type"]!.GetValue<string>());
        Assert.Equal(new[] { "memberId" }, schema["required"]!.AsArray().Select(n => n!.GetValue<string>()).ToArray());
        Assert.False(schema["additionalProperties"]!.GetValue<bool>());
    }

    [Fact]
    public void Read_only_mode_hides_write_tools()
    {
        var catalog = new ToolCatalog(Fixtures.Service, new CatalogOptions(ReadOnly: true));

        Assert.Equal(5, catalog.Tools.Count);
        Assert.Null(catalog.Get("book_class"));
    }

    [Fact]
    public void Allow_list_and_overrides_are_applied()
    {
        var catalog = new ToolCatalog(Fixtures.Service, new CatalogOptions(
            AllowedOperations: new HashSet<string> { "GetMember", "ListClasses" },
            Overrides: new Dictionary<string, ToolOverride>
            {
                ["GetMember"] = new("Look up one member by numeric id."),
                ["ListClasses"] = new(Hidden: true),
            }));

        var tool = Assert.Single(catalog.Tools);
        Assert.Equal("Look up one member by numeric id.", tool.Description);
    }

    [Theory]
    [InlineData("GetMembershipStatus", "get_membership_status")]
    [InlineData("SearchMembers", "search_members")]
    [InlineData("GetHTTPStatus", "get_http_status")]
    public void Snake_case(string input, string expected) => Assert.Equal(expected, ToolCatalog.ToSnakeCase(input));

    [Fact]
    public void Validation_messages_are_actionable()
    {
        var tool = new ToolCatalog(Fixtures.Service).Get("list_classes")!;

        Assert.Null(ToolCatalog.Validate(tool, new JsonObject { ["date"] = "2026-12-02" }));
        Assert.Contains("YYYY-MM-DD", ToolCatalog.Validate(tool, new JsonObject { ["date"] = "02/12/2026" }));
        Assert.Contains("Missing required", ToolCatalog.Validate(tool, new JsonObject()));
        Assert.Contains("Unknown argument", ToolCatalog.Validate(tool, new JsonObject { ["date"] = "2026-12-02", ["club"] = "x" }));
    }
}

public class McpServerTests
{
    static (McpServer Server, FakeSoapHandler Handler, StringWriter Audit) Create(string resultXml = "<BookingId>5001</BookingId><Status>Confirmed</Status>")
    {
        var handler = new FakeSoapHandler((_, body) =>
        {
            var op = body.Contains("BookClass") ? "BookClass" : "GetMember";
            return (HttpStatusCode.OK, Fixtures.SoapResponse(op, resultXml));
        });
        var audit = new StringWriter();
        var server = new McpServer(new ToolCatalog(Fixtures.Service), new SoapClient(new HttpClient(handler), Fixtures.Service), audit);
        return (server, handler, audit);
    }

    static JsonObject Call(string name, JsonObject args) => new()
    {
        ["jsonrpc"] = "2.0", ["id"] = 7, ["method"] = "tools/call",
        ["params"] = new JsonObject { ["name"] = name, ["arguments"] = args },
    };

    [Fact]
    public async Task Initialize_returns_capabilities_and_negotiated_version()
    {
        var (server, _, _) = Create();
        var res = await server.HandleAsync(new JsonObject
        {
            ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "initialize",
            ["params"] = new JsonObject { ["protocolVersion"] = "2024-11-05" },
        });

        Assert.Equal("2024-11-05", res!["result"]!["protocolVersion"]!.GetValue<string>());
        Assert.NotNull(res["result"]!["capabilities"]!["tools"]);
    }

    [Fact]
    public async Task Notifications_get_no_response()
    {
        var (server, _, _) = Create();
        Assert.Null(await server.HandleAsync(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" }));
    }

    [Fact]
    public async Task Unknown_method_is_a_json_rpc_error()
    {
        var (server, _, _) = Create();
        var res = await server.HandleAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 3, ["method"] = "prompts/list" });
        Assert.Equal(-32601, res!["error"]!["code"]!.GetValue<int>());
    }

    [Fact]
    public async Task Write_without_confirm_never_reaches_the_service()
    {
        var (server, handler, audit) = Create();

        var res = await server.HandleAsync(Call("book_class", new JsonObject { ["memberId"] = 101, ["classId"] = 905 }));

        Assert.True(res!["result"]!["isError"]!.GetValue<bool>());
        Assert.Contains("Not executed", res["result"]!["content"]![0]!["text"]!.GetValue<string>());
        Assert.Empty(handler.Requests);
        Assert.Contains("confirmation_required", audit.ToString());
    }

    [Fact]
    public async Task Confirmed_write_calls_the_service_without_the_confirm_flag()
    {
        var (server, handler, _) = Create();

        var res = await server.HandleAsync(Call("book_class", new JsonObject { ["memberId"] = 101, ["classId"] = 905, ["confirm"] = true }));

        Assert.False(res!["result"]!["isError"]!.GetValue<bool>());
        Assert.Equal(5001, res["result"]!["structuredContent"]!["result"]!["BookingId"]!.GetValue<long>());
        var sent = Assert.Single(handler.Requests);
        Assert.DoesNotContain("confirm", sent.Body);
    }

    [Fact]
    public async Task Invalid_arguments_are_returned_to_the_model_as_tool_errors()
    {
        var (server, handler, _) = Create();

        var res = await server.HandleAsync(Call("get_member", new JsonObject { ["memberId"] = "abc" }));

        Assert.True(res!["result"]!["isError"]!.GetValue<bool>());
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Audit_log_never_contains_argument_values()
    {
        var (server, _, audit) = Create("<Id>101</Id><FullName>Ana Torres</FullName>");

        await server.HandleAsync(Call("get_member", new JsonObject { ["memberId"] = 101 }));

        var log = audit.ToString();
        Assert.Contains("\"outcome\":\"ok\"", log);
        Assert.DoesNotContain("101", log.Replace("\"ms\"", ""));
        Assert.DoesNotContain("Ana", log);
    }
}
