using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;

namespace TabletopEngine.Mcp;

/// <summary>Builds the <see cref="CallToolResult"/> every tool returns, and fixes the
/// result-serialization convention the later slices (M2/M3) follow:
///
/// <list type="bullet">
/// <item><b>Success</b> — the payload DTO is written in the house style (<see cref="McpJson"/>)
/// into BOTH a single text block (for a human/console) and the result's StructuredContent (for a
/// machine), with IsError = false.</item>
/// <item><b>Domain error</b> — a recoverable problem the agent should see and react to: a bad
/// argument, an unknown op, later an unknown workspace, or a load/validate failure that blocks a
/// call. It is returned as a normal result with IsError = true and the body
/// <c>{ "error": { "code", "message", "detail"? } }</c>, where <c>code</c> is a stable dotted
/// string. It is NOT thrown.</item>
/// <item><b>Protocol / caller bugs</b> — an unknown tool, a malformed request, cancellation — are
/// left to the SDK, which answers with a JSON-RPC error. The tool layer does not model those.</item>
/// </list>
///
/// An engine record that already emits canonical JSON (ValidationReport via a DTO, BalanceReport
/// via ToJson, a GameRecord via GameJson.WriteRecord) is surfaced by parsing that text into a node
/// and passing it as the payload, so the engine's canonical, deterministic form is preserved rather
/// than re-serialized.</summary>
internal static class ToolResults
{
    public static CallToolResult Ok<T>(T payload) => Build(payload, isError: false);

    public static CallToolResult Error(string code, string message, JsonNode? detail = null) =>
        Build(new ToolErrorEnvelope(new ToolError(code, message, detail)), isError: true);

    private static CallToolResult Build<T>(T payload, bool isError)
    {
        // One serialization: the element is the structured content, and its raw text (compact,
        // camelCase — McpJson's house style) is the text block.
        var structured = JsonSerializer.SerializeToElement(payload, McpJson.Options);
        return new CallToolResult
        {
            Content = new List<ContentBlock> { new TextContentBlock { Text = structured.GetRawText() } },
            StructuredContent = structured,
            IsError = isError,
        };
    }
}

/// <summary>The body of a domain-error result: <c>{ "error": { "code", "message", "detail"? } }</c>.</summary>
internal sealed record ToolErrorEnvelope(ToolError Error);

internal sealed record ToolError(string Code, string Message, JsonNode? Detail = null);
