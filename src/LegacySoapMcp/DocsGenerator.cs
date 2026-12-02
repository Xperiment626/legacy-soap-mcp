using System.Text;
using LegacySoapMcp.Mcp;
using LegacySoapMcp.Soap;

namespace LegacySoapMcp;

/// <summary>
/// Step one on an undocumented API: write down what the WSDL actually says,
/// and how each operation will be exposed to the model.
/// </summary>
public static class DocsGenerator
{
    public static string Generate(WsdlService service, ToolCatalog catalog)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# {service.Name} API reference");
        sb.AppendLine();
        sb.AppendLine($"Generated from the WSDL by `legacy-soap-mcp --gen-docs`. Endpoint: `{service.Endpoint}`. Namespace: `{service.TargetNamespace}`.");
        sb.AppendLine();
        sb.AppendLine("| Operation | MCP tool | Kind | Parameters |");
        sb.AppendLine("|---|---|---|---|");
        foreach (var op in service.Operations)
        {
            var tool = catalog.Tools.FirstOrDefault(t => t.Operation.Name == op.Name);
            var kind = tool is null ? "not exposed" : tool.IsWrite ? "**write** (needs confirm)" : "read";
            var ps = op.Inputs.Count == 0
                ? "none"
                : string.Join(", ", op.Inputs.Select(p => $"`{p.Name}`: {p.XsdType}{(p.IsArray ? "[]" : "")}{(p.Required ? "" : " (optional)")}"));
            sb.AppendLine($"| {op.Name} | {(tool is null ? "—" : $"`{tool.Name}`")} | {kind} | {ps} |");
        }
        sb.AppendLine();
        foreach (var op in service.Operations)
        {
            sb.AppendLine($"## {op.Name}");
            sb.AppendLine();
            sb.AppendLine(op.Documentation ?? "_No documentation in the WSDL._");
            sb.AppendLine();
            sb.AppendLine($"SOAPAction: `{op.SoapAction}`");
            sb.AppendLine();
            sb.AppendLine("```xml");
            sb.AppendLine(SoapClient.BuildEnvelope(service.TargetNamespace, op,
                new System.Text.Json.Nodes.JsonObject(op.Inputs.Select(p =>
                    KeyValuePair.Create<string, System.Text.Json.Nodes.JsonNode?>(p.Name, $"{{{p.Name}}}")))).ToString());
            sb.AppendLine("```");
            sb.AppendLine();
        }
        return sb.ToString();
    }
}
