using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LegacySoapMcp;
using LegacySoapMcp.Mcp;
using LegacySoapMcp.Soap;

// legacy-soap-mcp: expose a SOAP/ASMX service to Claude (or any MCP client) as tools.
//
//   legacy-soap-mcp --wsdl http://host/Service.asmx?wsdl            run as an MCP server over stdio
//   legacy-soap-mcp --wsdl ./Service.wsdl --gen-docs docs/API.md     write API docs and exit
//
// Environment: LEGACY_WSDL, LEGACY_ENDPOINT, MCP_READ_ONLY=true, MCP_ALLOWED_OPERATIONS=Op1,Op2,
//              MCP_OVERRIDES=path/to/overrides.json

var opts = ParseArgs(args);
var wsdlSource = opts.GetValueOrDefault("wsdl") ?? Environment.GetEnvironmentVariable("LEGACY_WSDL");
if (string.IsNullOrWhiteSpace(wsdlSource))
{
    Console.Error.WriteLine("Missing --wsdl (URL or file path) or LEGACY_WSDL.");
    return 2;
}

var endpointText = opts.GetValueOrDefault("endpoint") ?? Environment.GetEnvironmentVariable("LEGACY_ENDPOINT");
using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };

string wsdlXml = Uri.TryCreate(wsdlSource, UriKind.Absolute, out var wsdlUri) && wsdlUri.Scheme.StartsWith("http")
    ? await http.GetStringAsync(wsdlUri)
    : await File.ReadAllTextAsync(wsdlSource);

var service = WsdlParser.Parse(wsdlXml, endpointText is null ? null : new Uri(endpointText));

var overridesPath = opts.GetValueOrDefault("overrides") ?? Environment.GetEnvironmentVariable("MCP_OVERRIDES");
var overrides = overridesPath is null
    ? null
    : JsonSerializer.Deserialize<Dictionary<string, ToolOverride>>(
        await File.ReadAllTextAsync(overridesPath), new JsonSerializerOptions(JsonSerializerDefaults.Web));

var allowed = Environment.GetEnvironmentVariable("MCP_ALLOWED_OPERATIONS")?
    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
    .ToHashSet(StringComparer.Ordinal);

var catalog = new ToolCatalog(service, new CatalogOptions(
    ReadOnly: string.Equals(Environment.GetEnvironmentVariable("MCP_READ_ONLY"), "true", StringComparison.OrdinalIgnoreCase),
    AllowedOperations: allowed,
    Overrides: overrides));

if (opts.TryGetValue("gen-docs", out var docsPath))
{
    await File.WriteAllTextAsync(docsPath!, DocsGenerator.Generate(service, catalog));
    Console.Error.WriteLine($"Wrote {docsPath} ({service.Operations.Count} operations).");
    return 0;
}

// stdio transport: one JSON-RPC message per line. stdout is reserved for protocol messages;
// logs and the audit trail go to stderr.
var server = new McpServer(catalog, new SoapClient(http, service), Console.Error);
Console.Error.WriteLine($"legacy-soap-mcp ready: {catalog.Tools.Count} tools from {service.Name} at {service.Endpoint}");

var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
using var stdin = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

while (!cts.IsCancellationRequested && await stdin.ReadLineAsync(cts.Token) is { } line)
{
    if (string.IsNullOrWhiteSpace(line)) continue;
    JsonObject? reply;
    try
    {
        reply = JsonNode.Parse(line) is JsonObject msg
            ? await server.HandleAsync(msg, cts.Token)
            : ParseError("Expected a JSON object.");
    }
    catch (JsonException)
    {
        reply = ParseError("Parse error.");
    }
    if (reply is not null) await stdout.WriteLineAsync(reply.ToJsonString());
}
return 0;

static JsonObject ParseError(string message) => new()
{
    ["jsonrpc"] = "2.0",
    ["id"] = null,
    ["error"] = new JsonObject { ["code"] = -32700, ["message"] = message },
};

static Dictionary<string, string?> ParseArgs(string[] argv)
{
    var d = new Dictionary<string, string?>(StringComparer.Ordinal);
    for (var i = 0; i < argv.Length; i++)
    {
        if (!argv[i].StartsWith("--")) continue;
        var key = argv[i][2..];
        d[key] = i + 1 < argv.Length && !argv[i + 1].StartsWith("--") ? argv[++i] : null;
    }
    return d;
}
