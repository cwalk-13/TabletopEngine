using System.Collections.Generic;
using System.Collections.Immutable;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TabletopEngine.Definitions;

namespace TabletopEngine.Mcp;

/// <summary>Groups 1 (workspace lifecycle), 3 (read) and 4 (mutate) of the authoring surface
/// (01-authoring-server.md §4). Every mutation applies a pure GameDefinition → GameDefinition step
/// by editing the canonical bundle (<see cref="DefinitionBundle"/>) and reading it back, recomputes
/// the hash, re-validates, and returns the new hash with the full current report.</summary>
internal static class WorkspaceTools
{
    public static IEnumerable<McpServerTool> CreateAll()
    {
        yield return Tool((Func<string, CallToolResult>)OpenWorkspace, "open_workspace", "Open a game folder",
            "Load a game folder (DefinitionJson.ReadDefinitionFolder) as a workspace, surfacing the parse "
            + "diagnostics immediately. Returns { workspaceId, hash, parse, sections }. 'path' should be "
            + "absolute (it is read on the server). A folder that parses with errors still opens.", readOnly: false);

        yield return Tool((Func<JsonElement, CallToolResult>)CreateWorkspace, "create_workspace", "Create a workspace",
            "Create a new, nearly-empty workspace from a minimal 'game' section object "
            + "({ id, name, version, schema, seats, kinds }). Other sections default to empty; build them "
            + "up with write_element / write_section. Returns { workspaceId, hash }.", readOnly: false);

        yield return Tool((Func<string, string?, CallToolResult>)SaveWorkspace, "save_workspace", "Save a workspace to disk",
            "Write the workspace's definition to disk as a clean per-section file map "
            + "(DefinitionJson.WriteDefinitionFiles). 'path' defaults to the folder it was opened from. "
            + "Returns { path, files, hash }.", readOnly: false);

        yield return Tool((Func<string, CallToolResult>)CloseWorkspace, "close_workspace", "Close a workspace",
            "Discard an in-memory workspace. Returns { ok }.", readOnly: false, destructive: true);

        yield return Tool((Func<CallToolResult>)ListWorkspaces, "list_workspaces", "List open workspaces",
            "List the open workspaces: { workspaces: [{ id, origin, hash, dirty }] }.", readOnly: true);

        yield return Tool((Func<string, string?, CallToolResult>)ListElements, "list_elements", "List authorable elements",
            "The navigable map of the definition: every element's path, grouped by section "
            + "(entities/<id>, actions/<i>, counters/<i>, procedures/<id>, …; one-file sections like flow "
            + "as the section itself). Pass 'section' to restrict to one. Paths use the validator's scheme: "
            + "map sections by key, array sections by index.", readOnly: true);

        yield return Tool((Func<string, string, CallToolResult>)ReadElement, "read_element", "Read one element",
            "Return the JSON of the element at 'path' (e.g. entities/crane, actions/1, "
            + "entities/crane/abilities/0/effect/steps/1). The path is the validator's diagnostic path.", readOnly: true);

        yield return Tool((Func<string, CallToolResult>)ReadDefinition, "read_definition", "Read the whole definition",
            "Return the whole definition as the canonical bundle (DefinitionJson.WriteDefinition) — an "
            + "escape hatch for whole-file reasoning.", readOnly: true);

        yield return Tool((Func<string, string, JsonElement, CallToolResult>)WriteElement, "write_element", "Create or replace an element",
            "Create or replace the element at 'path' with 'json'. Re-validates and returns "
            + "{ hash, diagnostics (the full current report), newOrChanged }. The returned diagnostics are "
            + "'structurally valid', not 'correct' — most in-effect references are not statically checked; "
            + "fuzz is the real correctness net. Watch the latent footguns validate will NOT flag (see "
            + "describe_diagnostics): write deck-math as a checks.invariant, not an inert checks.expect; "
            + "a bare $var in a payload 'where' or a call/emit arg is matched literally (prefer a seat id "
            + "or an object form); and $this as a giveUp 'from' target resolves to the empty set — author "
            + "a carrier give-up via a selector, not \"$this\".", readOnly: false);

        yield return Tool((Func<string, string, CallToolResult>)DeleteElement, "delete_element", "Delete an element",
            "Remove the element at 'path'. Re-validates and returns { hash, diagnostics } — a now-dangling "
            + "reference shows up in the report at its own path.", readOnly: false, destructive: true);

        yield return Tool((Func<string, string, JsonElement, CallToolResult>)WriteSection, "write_section", "Replace a whole section",
            "Replace an entire section (the coarse escape hatch — all entities, all actions). 'section' is a "
            + "section name; 'json' is its body (an array for counters/zones/actions/rules, an object for map "
            + "sections, the section object for one-file sections). Returns { hash, diagnostics }.", readOnly: false);
    }

    private static McpServerTool Tool(Delegate handler, string name, string title, string description, bool readOnly, bool destructive = false) =>
        McpServerTool.Create(handler, new McpServerToolCreateOptions
        {
            Name = name,
            Title = title,
            Description = description,
            ReadOnly = readOnly,
            Destructive = destructive,
            OpenWorld = false,
        });

    // ---- Group 1: lifecycle ------------------------------------------------------------------

    private static CallToolResult OpenWorkspace(
        [Description("Absolute path to a game folder (read on the server).")] string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return ToolResults.Error("badArgument", "open_workspace needs a non-empty 'path'.");
        }

        GameDefinition def;
        ValidationReport parse;
        try
        {
            def = DefinitionJson.ReadDefinitionFolder(path, out parse);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return ToolResults.Error("workspace.openFailed", $"Could not read '{path}': {ex.Message}");
        }

        var hash = DefinitionJson.HashDefinition(def);
        var id = WorkspaceStore.NewId();
        WorkspaceStore.Add(new Workspace { Id = id, Definition = def, Origin = path, Hash = hash, LastParse = parse, Dirty = false });

        var bundle = DefinitionBundle.ToBundle(def);
        var sections = DefinitionBundle.Elements(bundle).Where(e => e.Paths.Length > 0).Select(e => e.Section);
        return ToolResults.Ok(new OpenResult(id, hash, Dtos.ToDtos(parse), [.. sections]));
    }

    private static CallToolResult CreateWorkspace(
        [Description("The minimal 'game' section object: { id, name, version, schema, seats, kinds }.")] JsonElement game)
    {
        if (game.ValueKind != JsonValueKind.Object)
        {
            return ToolResults.Error("badArgument", "create_workspace needs a 'game' object.");
        }

        var bundle = new JsonObject { ["game"] = JsonNode.Parse(game.GetRawText()) };
        var def = DefinitionBundle.FromBundle(bundle, out var parse);
        var hash = DefinitionJson.HashDefinition(def);
        var id = WorkspaceStore.NewId();
        WorkspaceStore.Add(new Workspace { Id = id, Definition = def, Origin = null, Hash = hash, LastParse = parse, Dirty = true });
        return ToolResults.Ok(new CreateResult(id, hash));
    }

    private static CallToolResult SaveWorkspace(
        [Description("Workspace id.")] string workspaceId,
        [Description("Destination folder; defaults to the folder the workspace was opened from.")] string? path = null)
    {
        lock (WorkspaceStore.Gate)
        {
            if (!WorkspaceStore.TryGet(workspaceId, out var ws))
            {
                return UnknownWorkspace(workspaceId);
            }

            var target = string.IsNullOrWhiteSpace(path) ? ws.Origin : path;
            if (string.IsNullOrWhiteSpace(target))
            {
                return ToolResults.Error("workspace.noPath", "This workspace has no origin; pass 'path'.");
            }

            var files = DefinitionJson.WriteDefinitionFiles(ws.Definition);
            try
            {
                Directory.CreateDirectory(target);
                foreach (var (name, text) in files)
                {
                    File.WriteAllText(Path.Combine(target, name), text);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return ToolResults.Error("workspace.saveFailed", $"Could not write to '{target}': {ex.Message}");
            }

            ws.Origin = target;
            ws.Dirty = false;
            return ToolResults.Ok(new SaveResult(target, [.. files.Keys], ws.Hash));
        }
    }

    private static CallToolResult CloseWorkspace([Description("Workspace id.")] string workspaceId) =>
        WorkspaceStore.Remove(workspaceId)
            ? ToolResults.Ok(new CloseResult(true))
            : UnknownWorkspace(workspaceId);

    private static CallToolResult ListWorkspaces() => ToolResults.Ok(new ListWorkspacesResult(
        [.. WorkspaceStore.Snapshot().Select(w => new WorkspaceInfo(w.Id, w.Origin, w.Hash, w.Dirty))]));

    // ---- Group 3: read -----------------------------------------------------------------------

    private static CallToolResult ListElements(
        [Description("Workspace id.")] string workspaceId,
        [Description("Optional: a single section name to restrict to.")] string? section = null)
    {
        lock (WorkspaceStore.Gate)
        {
            if (!WorkspaceStore.TryGet(workspaceId, out var ws))
            {
                return UnknownWorkspace(workspaceId);
            }

            if (section is { } s && !DefinitionBundle.IsKnownSection(s))
            {
                return ToolResults.Error("section.unknown", $"'{s}' is not a definition section.");
            }

            var bundle = DefinitionBundle.ToBundle(ws.Definition);
            var all = DefinitionBundle.Elements(bundle);
            var chosen = section is { } sec ? all.Where(e => e.Section == sec) : all;
            return ToolResults.Ok(new ListElementsResult([.. chosen.Select(e => new SectionElements(e.Section, e.Paths))]));
        }
    }

    private static CallToolResult ReadElement(
        [Description("Workspace id.")] string workspaceId,
        [Description("Element path, e.g. entities/crane or entities/crane/abilities/0/effect/steps/1.")] string path)
    {
        lock (WorkspaceStore.Gate)
        {
            if (!WorkspaceStore.TryGet(workspaceId, out var ws))
            {
                return UnknownWorkspace(workspaceId);
            }

            var segments = DefinitionBundle.ParsePath(path);
            if (segments.Length == 0)
            {
                return ToolResults.Error("path.invalid", "read_element needs a non-empty 'path'.");
            }

            var bundle = DefinitionBundle.ToBundle(ws.Definition);
            var node = DefinitionBundle.Resolve(bundle, segments);
            if (node is null)
            {
                return ToolResults.Error("path.notFound", $"No element at '{path}'.");
            }

            return ToolResults.Ok(node.DeepClone());
        }
    }

    private static CallToolResult ReadDefinition([Description("Workspace id.")] string workspaceId)
    {
        lock (WorkspaceStore.Gate)
        {
            if (!WorkspaceStore.TryGet(workspaceId, out var ws))
            {
                return UnknownWorkspace(workspaceId);
            }

            return ToolResults.Ok(DefinitionBundle.ToBundle(ws.Definition));
        }
    }

    // ---- Group 4: mutate ---------------------------------------------------------------------

    private static CallToolResult WriteElement(
        [Description("Workspace id.")] string workspaceId,
        [Description("Element path to create or replace.")] string path,
        [Description("The element's JSON.")] JsonElement json)
    {
        lock (WorkspaceStore.Gate)
        {
            if (!WorkspaceStore.TryGet(workspaceId, out var ws))
            {
                return UnknownWorkspace(workspaceId);
            }

            var segments = DefinitionBundle.ParsePath(path);
            if (segments.Length == 0)
            {
                return ToolResults.Error("path.invalid", "write_element needs a non-empty 'path'.");
            }

            if (json.ValueKind == JsonValueKind.Undefined)
            {
                return ToolResults.Error("badArgument", "write_element needs 'json'.");
            }

            var bundle = DefinitionBundle.ToBundle(ws.Definition);
            var outcome = DefinitionBundle.SetAt(bundle, segments, JsonNode.Parse(json.GetRawText()));
            return outcome == DefinitionBundle.EditOutcome.Ok
                ? Commit(ws, bundle, path)
                : EditError(outcome, path);
        }
    }

    private static CallToolResult DeleteElement(
        [Description("Workspace id.")] string workspaceId,
        [Description("Element path to remove.")] string path)
    {
        lock (WorkspaceStore.Gate)
        {
            if (!WorkspaceStore.TryGet(workspaceId, out var ws))
            {
                return UnknownWorkspace(workspaceId);
            }

            var segments = DefinitionBundle.ParsePath(path);
            if (segments.Length == 0)
            {
                return ToolResults.Error("path.invalid", "delete_element needs a non-empty 'path'.");
            }

            var bundle = DefinitionBundle.ToBundle(ws.Definition);
            var outcome = DefinitionBundle.DeleteAt(bundle, segments);
            return outcome == DefinitionBundle.EditOutcome.Ok
                ? Commit(ws, bundle, changedPath: null)
                : EditError(outcome, path);
        }
    }

    private static CallToolResult WriteSection(
        [Description("Workspace id.")] string workspaceId,
        [Description("Section name, e.g. entities, actions, counters, flow.")] string section,
        [Description("The section body.")] JsonElement json)
    {
        lock (WorkspaceStore.Gate)
        {
            if (!WorkspaceStore.TryGet(workspaceId, out var ws))
            {
                return UnknownWorkspace(workspaceId);
            }

            if (!DefinitionBundle.IsKnownSection(section))
            {
                return ToolResults.Error("section.unknown", $"'{section}' is not a definition section.");
            }

            if (json.ValueKind == JsonValueKind.Undefined)
            {
                return ToolResults.Error("badArgument", "write_section needs 'json'.");
            }

            var bundle = DefinitionBundle.ToBundle(ws.Definition);
            bundle[section] = JsonNode.Parse(json.GetRawText());
            return Commit(ws, bundle, section);
        }
    }

    // ---- shared ------------------------------------------------------------------------------

    /// <summary>Read the edited bundle back, recompute hash, re-validate, update the workspace, and
    /// return the new hash with the full current report (parse diagnostics then semantic).</summary>
    private static CallToolResult Commit(Workspace ws, JsonObject bundle, string? changedPath)
    {
        GameDefinition def;
        ValidationReport parse;
        try
        {
            def = DefinitionBundle.FromBundle(bundle, out parse);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return ToolResults.Error("edit.readBackFailed", $"The edited definition could not be read back: {ex.Message}");
        }

        var semantic = DefinitionJson.Validate(def);
        var combined = new ValidationReport(parse.Diagnostics.AddRange(semantic.Diagnostics));

        ws.Definition = def;
        ws.Hash = DefinitionJson.HashDefinition(def);
        ws.LastParse = parse;
        ws.LastValidate = semantic;
        ws.Dirty = true;

        return ToolResults.Ok(new MutationResult(ws.Hash, Dtos.ToReportDto(combined), changedPath));
    }

    private static CallToolResult EditError(DefinitionBundle.EditOutcome outcome, string path) => outcome switch
    {
        DefinitionBundle.EditOutcome.ParentMissing =>
            ToolResults.Error("path.notFound", $"The parent of '{path}' does not exist; create the containing element first."),
        DefinitionBundle.EditOutcome.KeyMissing =>
            ToolResults.Error("path.notFound", $"No element at '{path}' to remove."),
        DefinitionBundle.EditOutcome.IndexOutOfRange =>
            ToolResults.Error("path.notFound", $"The index in '{path}' is out of range."),
        DefinitionBundle.EditOutcome.NotNavigable =>
            ToolResults.Error("path.invalid", $"'{path}' descends into a value that is not an object or array."),
        _ => ToolResults.Error("path.invalid", $"'{path}' uses a non-index segment on an array section."),
    };

    private static CallToolResult UnknownWorkspace(string id) =>
        ToolResults.Error("workspace.unknown", $"No open workspace '{id}'. Open or create one first.");
}
