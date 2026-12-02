using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using LegacySoapMcp.Soap;

namespace LegacySoapMcp.Mcp;

/// <summary>
/// A minimal MCP server (JSON-RPC 2.0, protocol revision 2025-06-18) that exposes the
/// SOAP operations in a <see cref="ToolCatalog"/> as MCP tools. Transport-agnostic:
/// feed it one parsed message at a time and write back whatever it returns.
/// </summary>
public sealed class McpServer(ToolCatalog catalog, SoapClient soap, TextWriter? auditLog = null)
{
    public const string ProtocolVersion = "2025-06-18";
    static readonly string[] SupportedVersions = [ProtocolVersion, "2025-03-26", "2024-11-05"];

    public async Task<JsonObject?> HandleAsync(JsonObject message, CancellationToken ct = default)
    {
        var id = message["id"]?.DeepClone();
        var method = message["method"]?.GetValue<string>();

        // Notifications (no id) never get a response.
        if (id is null) return null;

        if (method is null) return Error(id, -32600, "Invalid request: missing method.");

        try
        {
            return method switch
            {
                "initialize" => Result(id, Initialize(message["params"] as JsonObject)),
                "ping" => Result(id, new JsonObject()),
                "tools/list" => Result(id, ListTools()),
                "tools/call" => await CallToolAsync(id, message["params"] as JsonObject, ct),
                _ => Error(id, -32601, $"Method not found: {method}"),
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Error(id, -32603, "Internal error: " + ex.Message);
        }
    }

    JsonObject Initialize(JsonObject? p)
    {
        var requested = p?["protocolVersion"]?.GetValue<string>();
        var version = requested is not null && SupportedVersions.Contains(requested) ? requested : ProtocolVersion;
        return new JsonObject
        {
            ["protocolVersion"] = version,
            ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
            ["serverInfo"] = new JsonObject { ["name"] = "legacy-soap-mcp", ["version"] = "0.1.0" },
            ["instructions"] =
                $"Tools for the '{soap.Service.Name}' SOAP API. Read tools are safe to call. " +
                "Tools that change data return a preview first; ask the user to confirm before calling them again with confirm=true.",
        };
    }

    JsonObject ListTools()
    {
        var tools = new JsonArray();
        foreach (var t in catalog.Tools.OrderBy(t => t.Name, StringComparer.Ordinal))
            tools.Add(new JsonObject
            {
                ["name"] = t.Name,
                ["description"] = t.Description,
                ["inputSchema"] = t.InputSchema.DeepClone(),
                ["annotations"] = new JsonObject
                {
                    ["readOnlyHint"] = !t.IsWrite,
                    ["destructiveHint"] = t.IsWrite,
                    ["openWorldHint"] = false,
                },
            });
        return new JsonObject { ["tools"] = tools };
    }

    async Task<JsonObject> CallToolAsync(JsonNode id, JsonObject? p, CancellationToken ct)
    {
        var name = p?["name"]?.GetValue<string>();
        if (name is null) return Error(id, -32602, "Invalid params: missing tool name.");
        var tool = catalog.Get(name);
        if (tool is null) return Error(id, -32602, $"Unknown tool: {name}");

        var args = p!["arguments"] as JsonObject ?? new JsonObject();
        var sw = Stopwatch.StartNew();

        if (ToolCatalog.Validate(tool, args) is { } validationError)
        {
            Audit(tool, confirmed: false, outcome: "invalid_args", sw);
            return Result(id, ToolText(validationError, isError: true));
        }

        var confirmed = args[ToolCatalog.ConfirmArg]?.GetValue<bool>() == true;
        if (tool.IsWrite && !confirmed)
        {
            Audit(tool, confirmed: false, outcome: "confirmation_required", sw);
            var preview = new JsonObject(args.Where(kv => kv.Key != ToolCatalog.ConfirmArg)
                .Select(kv => KeyValuePair.Create(kv.Key, kv.Value?.DeepClone())));
            return Result(id, ToolText(
                $"Not executed. {tool.Operation.Name} would run with {preview.ToJsonString()}. " +
                "Show this to the user and call again with confirm=true only if they agree.",
                isError: true));
        }

        var soapArgs = new JsonObject(args.Where(kv => kv.Key != ToolCatalog.ConfirmArg)
            .Select(kv => KeyValuePair.Create(kv.Key, kv.Value?.DeepClone())));
        try
        {
            var result = await soap.CallAsync(tool.Operation, soapArgs, ct);
            Audit(tool, confirmed, "ok", sw);
            var payload = new JsonObject { ["result"] = result };
            return Result(id, new JsonObject
            {
                ["content"] = new JsonArray(new JsonObject
                {
                    ["type"] = "text",
                    ["text"] = payload.ToJsonString(new JsonSerializerOptions { WriteIndented = false }),
                }),
                ["structuredContent"] = payload,
                ["isError"] = false,
            });
        }
        catch (SoapFaultException fault)
        {
            Audit(tool, confirmed, "soap_fault", sw);
            return Result(id, ToolText($"The service rejected the call: {fault.Message}", isError: true));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            Audit(tool, confirmed, "transport_error", sw);
            return Result(id, ToolText($"Could not reach the service ({ex.GetType().Name}). Try again later or tell the user.", isError: true));
        }
    }

    // Audit lines never include argument values: legacy systems are full of personal data.
    void Audit(ToolDef tool, bool confirmed, string outcome, Stopwatch sw)
    {
        auditLog?.WriteLine(new JsonObject
        {
            ["ts"] = DateTimeOffset.UtcNow.ToString("O"),
            ["tool"] = tool.Name,
            ["write"] = tool.IsWrite,
            ["confirmed"] = confirmed,
            ["outcome"] = outcome,
            ["ms"] = sw.ElapsedMilliseconds,
        }.ToJsonString());
    }

    static JsonObject ToolText(string text, bool isError) => new()
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
        ["isError"] = isError,
    };

    static JsonObject Result(JsonNode id, JsonObject result) =>
        new() { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };

    static JsonObject Error(JsonNode id, int code, string message) =>
        new() { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = message } };
}
