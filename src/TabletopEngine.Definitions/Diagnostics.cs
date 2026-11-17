using System.Collections.Immutable;
using System.Linq;

namespace TabletopEngine.Definitions;

public enum Severity { Error, Warning }

/// <summary>Path is the element's stable id path, e.g. "cards/spelunker/abilities/0/effect/steps/1".
/// File/Line/Column are set only for raw JSON parse errors (ValidateFiles).</summary>
public sealed record Diagnostic(Severity Severity, string Code, string Message, string Path, string? File = null, int? Line = null, int? Column = null);

/// <summary>Deliberately placed in TabletopEngine.Definitions, not alongside the other runtime
/// types in TabletopEngine.Core: docs/engine-design/01-design.md says validation "lives in
/// TabletopEngine.Definitions" and "an editor can validate without loading the runtime", and
/// Definitions has zero project references. See the build log for this call.</summary>
public sealed record ValidationReport(ImmutableArray<Diagnostic> Diagnostics)
{
    public bool IsValid => !Diagnostics.Any(d => d.Severity == Severity.Error);
}
