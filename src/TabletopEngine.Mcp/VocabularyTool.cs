using System.Collections.Generic;
using System.Collections.Immutable;
using System.ComponentModel;
using System.Linq;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TabletopEngine.Definitions;

namespace TabletopEngine.Mcp;

/// <summary>Group 2 "describe the vocabulary" discovery tool (docs/mcp-design/01-authoring-server.md
/// §4). It projects <see cref="OpCatalog"/> — the single source of op truth
/// (docs/engine-reference/03-authoring.md §3, §11) — into JSON: per op its name, group, the fields
/// OpCatalog catalogues as references or binds, the backing record type, and the engine events it
/// can emit. OpCatalog, not <c>ExportSchema</c>, is the authoritative op reference.</summary>
internal static class VocabularyTool
{
    public static McpServerTool Create() => McpServerTool.Create(
        (Func<string?, CallToolResult>)DescribeVocabulary,
        new McpServerToolCreateOptions
        {
            Name = "describe_vocabulary",
            Title = "Describe the op vocabulary",
            Description =
                "Return the engine's op catalogue (OpCatalog) — the authoritative op reference for "
                + "authoring effects. Per op: its name, group (control/choice/change), the fields "
                + "OpCatalog flags as a reference (refers = counter/procedure/event/ability/zone/…) or "
                + "as binding a new variable (binds = true), the backing record type, and the engine "
                + "events it can emit. Note OpCatalog catalogues only the reference/binding fields; an "
                + "op's other, structurally-checked fields are documented in "
                + "docs/engine-reference/03-authoring.md §3. Pass 'op' to describe one op, or omit it "
                + "for the whole 25-op catalogue.",
            ReadOnly = true,
            Idempotent = true,
            Destructive = false,
            OpenWorld = false,
        });

    private static CallToolResult DescribeVocabulary(
        [Description("A single op name to describe (e.g. \"pay\"). Omit to return every op.")]
        string? op = null)
    {
        if (string.IsNullOrWhiteSpace(op))
        {
            return ToolResults.Ok(Catalogue(OpCatalog.All));
        }

        var info = OpCatalog.TryGet(op);
        if (info is null)
        {
            var detail = McpJson.ToNode(new { knownOps = OpCatalog.All.Select(o => o.Name) });
            return ToolResults.Error(
                "vocabulary.unknownOp",
                $"'{op}' is not a known op. The engine vocabulary has exactly {OpCatalog.All.Length} ops.",
                detail);
        }

        return ToolResults.Ok(Catalogue([info]));
    }

    private static VocabularyResult Catalogue(IReadOnlyList<OpInfo> ops) =>
        new(ops.Count, [.. ops.Select(Describe)]);

    private static OpDescriptor Describe(OpInfo op) => new(
        op.Name,
        op.Group,
        op.RecordType.Name,
        op.Emits,
        [.. op.Fields.Select(f => new FieldDescriptor(f.Name, f.Refers, f.Binds))]);
}

/// <summary>describe_vocabulary's result payload: the op count plus a descriptor per op.</summary>
internal sealed record VocabularyResult(int OpCount, ImmutableArray<OpDescriptor> Ops);

/// <summary>One op as the tool reports it. <c>Group</c> and each field's <c>Refers</c> serialize as
/// camelCase enum strings (control/choice/change; none/counter/procedure/event/ability/…).</summary>
internal sealed record OpDescriptor(
    string Name,
    OpGroup Group,
    string RecordType,
    ImmutableArray<string> Emits,
    ImmutableArray<FieldDescriptor> Fields);

internal sealed record FieldDescriptor(string Name, RefKind Refers, bool Binds);
