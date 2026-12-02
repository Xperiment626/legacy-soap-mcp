using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LegacySoapMcp.Soap;

namespace LegacySoapMcp.Mcp;

/// <summary>An MCP tool generated from one SOAP operation.</summary>
public sealed record ToolDef(string Name, string Description, JsonObject InputSchema, bool IsWrite, WsdlOperation Operation);

/// <summary>Optional human-written hints that make generated tools easier for a model to use.</summary>
public sealed record ToolOverride(string? Description = null, bool? IsWrite = null, bool Hidden = false);

public sealed record CatalogOptions(
    bool ReadOnly = false,
    IReadOnlySet<string>? AllowedOperations = null,
    IReadOnlyDictionary<string, ToolOverride>? Overrides = null);

/// <summary>
/// Turns WSDL operations into MCP tools: names, JSON Schemas, read/write classification,
/// and argument validation. Write operations always require an explicit confirm flag.
/// </summary>
public sealed partial class ToolCatalog
{
    public const string ConfirmArg = "confirm";

    // Verbs that change state in typical line-of-business APIs. Anything matching is treated
    // as a write unless an override says otherwise; unknown verbs default to read-only.
    [GeneratedRegex("^(Create|Update|Delete|Remove|Add|Insert|Save|Set|Book|Cancel|Submit|Post|Change|Reset|Pay|Refund|Charge|Send|Assign|Approve|Reject)", RegexOptions.CultureInvariant)]
    private static partial Regex WriteVerb();

    readonly Dictionary<string, ToolDef> _tools;

    public ToolCatalog(WsdlService service, CatalogOptions? options = null)
    {
        options ??= new CatalogOptions();
        _tools = new Dictionary<string, ToolDef>(StringComparer.Ordinal);

        foreach (var op in service.Operations)
        {
            var ov = options.Overrides?.GetValueOrDefault(op.Name);
            if (ov?.Hidden == true) continue;
            if (options.AllowedOperations is { Count: > 0 } allow && !allow.Contains(op.Name)) continue;

            var isWrite = ov?.IsWrite ?? WriteVerb().IsMatch(op.Name);
            if (isWrite && options.ReadOnly) continue;

            var name = ToSnakeCase(op.Name);
            var description = ov?.Description ?? op.Documentation ?? $"Calls the legacy SOAP operation {op.Name}.";
            if (isWrite)
                description += " This CHANGES data. First call it without confirm to get a preview, ask the user, and only then call again with confirm=true.";

            _tools[name] = new ToolDef(name, description, BuildSchema(op, isWrite), isWrite, op);
        }
    }

    public IReadOnlyCollection<ToolDef> Tools => _tools.Values;

    public ToolDef? Get(string name) => _tools.GetValueOrDefault(name);

    public static string ToSnakeCase(string pascal) =>
        Regex.Replace(pascal, "(?<=[a-z0-9])([A-Z])|(?<=[A-Z])([A-Z][a-z])", "_$1$2").ToLowerInvariant();

    static JsonObject BuildSchema(WsdlOperation op, bool isWrite)
    {
        var props = new JsonObject();
        var required = new JsonArray();
        foreach (var p in op.Inputs)
        {
            var schema = XsdToJsonSchema(p.XsdType);
            props[p.Name] = p.IsArray ? new JsonObject { ["type"] = "array", ["items"] = schema } : schema;
            if (p.Required) required.Add(p.Name);
        }

        if (isWrite)
            props[ConfirmArg] = new JsonObject
            {
                ["type"] = "boolean",
                ["description"] = "Set to true only after the user has explicitly confirmed this exact change.",
            };

        return new JsonObject
        {
            ["type"] = "object",
            ["properties"] = props,
            ["required"] = required,
            ["additionalProperties"] = false,
        };
    }

    public static JsonObject XsdToJsonSchema(string xsdType) => xsdType switch
    {
        "int" or "long" or "short" or "byte" or "unsignedInt" or "unsignedShort" or "unsignedLong" or "integer"
            => new JsonObject { ["type"] = "integer" },
        "decimal" or "double" or "float" => new JsonObject { ["type"] = "number" },
        "boolean" => new JsonObject { ["type"] = "boolean" },
        "date" => new JsonObject { ["type"] = "string", ["format"] = "date", ["description"] = "YYYY-MM-DD" },
        "dateTime" => new JsonObject { ["type"] = "string", ["format"] = "date-time" },
        _ => new JsonObject { ["type"] = "string" },
    };

    /// <summary>
    /// Validates arguments against the generated schema. Returns null when valid, otherwise
    /// a message written for the model so it can fix the call and retry.
    /// </summary>
    public static string? Validate(ToolDef tool, JsonObject args)
    {
        var props = tool.InputSchema["properties"]!.AsObject();
        foreach (var (key, _) in args)
            if (!props.ContainsKey(key))
                return $"Unknown argument '{key}'. Allowed: {string.Join(", ", props.Select(p => p.Key))}.";

        foreach (var p in tool.Operation.Inputs)
        {
            if (!args.TryGetPropertyValue(p.Name, out var value) || value is null)
            {
                if (p.Required) return $"Missing required argument '{p.Name}'.";
                continue;
            }
            if (p.IsArray)
            {
                if (value is not JsonArray arr) return $"Argument '{p.Name}' must be an array.";
                foreach (var item in arr)
                    if (CheckScalar(p.XsdType, item) is { } err) return $"'{p.Name}': {err}";
                continue;
            }
            if (CheckScalar(p.XsdType, value) is { } error) return $"'{p.Name}': {error}";
        }

        if (args.TryGetPropertyValue(ConfirmArg, out var c) && c is not null
            && c.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False))
            return "'confirm' must be a boolean.";

        return null;
    }

    static string? CheckScalar(string xsdType, JsonNode? node)
    {
        if (node is not JsonValue v) return "expected a single value, not an object or array.";
        var kind = v.GetValueKind();
        var type = XsdToJsonSchema(xsdType)["type"]!.GetValue<string>();
        switch (type)
        {
            case "integer":
                return kind == JsonValueKind.Number
                       && decimal.TryParse(v.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
                       && n == decimal.Truncate(n)
                    ? null
                    : "expected an integer.";
            case "number":
                return kind == JsonValueKind.Number ? null : "expected a number.";
            case "boolean":
                return kind is JsonValueKind.True or JsonValueKind.False ? null : "expected true or false.";
            default:
                if (kind != JsonValueKind.String) return "expected a string.";
                var s = v.GetValue<string>();
                if (xsdType == "date" && !DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                    return "expected a date as YYYY-MM-DD.";
                if (xsdType == "dateTime" && !DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _))
                    return "expected an ISO 8601 date-time.";
                return null;
        }
    }
}
