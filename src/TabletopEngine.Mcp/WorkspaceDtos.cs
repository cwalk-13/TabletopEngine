using System.Collections.Immutable;
using System.Linq;
using TabletopEngine.Definitions;

namespace TabletopEngine.Mcp;

// Result payloads for the workspace tools, written through the house serializer (McpJson). Enums
// (Severity) serialize as camelCase strings. Null fields are omitted.

internal sealed record OpenResult(string WorkspaceId, string Hash, ImmutableArray<DiagnosticDto> Parse, ImmutableArray<string> Sections);

internal sealed record CreateResult(string WorkspaceId, string Hash);

internal sealed record SaveResult(string Path, ImmutableArray<string> Files, string Hash);

internal sealed record CloseResult(bool Ok);

internal sealed record WorkspaceInfo(string Id, string? Origin, string Hash, bool Dirty);

internal sealed record ListWorkspacesResult(ImmutableArray<WorkspaceInfo> Workspaces);

internal sealed record SectionElements(string Section, ImmutableArray<string> Paths);

internal sealed record ListElementsResult(ImmutableArray<SectionElements> Sections);

/// <summary>What every mutation returns: the new hash and the full current report. NewOrChanged is
/// the path a write created/changed (omitted for delete / write_section).</summary>
internal sealed record MutationResult(string Hash, ValidationReportDto Diagnostics, string? NewOrChanged = null);

/// <summary>The JSON projection of a ValidationReport — the serialization convention for diagnostics
/// recorded in M0 and used by every validate-bearing tool.</summary>
internal sealed record ValidationReportDto(bool IsValid, ImmutableArray<DiagnosticDto> Diagnostics);

internal sealed record DiagnosticDto(Severity Severity, string Code, string Message, string Path, string? File, int? Line, int? Column);

internal static class Dtos
{
    public static ImmutableArray<DiagnosticDto> ToDtos(ValidationReport report) =>
        [.. report.Diagnostics.Select(d => new DiagnosticDto(d.Severity, d.Code, d.Message, d.Path, d.File, d.Line, d.Column))];

    public static ValidationReportDto ToReportDto(ValidationReport report) => new(report.IsValid, ToDtos(report));
}
