using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using AIGuiders.Platform.Execution.LanguageIntelligence.Relations;
using Cdp.ScriptableIde;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Passenger.App.Workspace;
using Passenger.Core;

namespace Passenger.App.Mcp;

public sealed partial class PassengerTools
{
    private IdeCommandPlane? commandPlane;

    internal IdeCommandPlane CommandPlane => commandPlane ??= new IdeCommandPlane(window);

    [McpServerTool(Name = McpTools.Land, Title = "Land on an anchor", Destructive = false), Description(
        "Resolves a [Kind:Nav; ...] or [Kind:CodeEdit; ...] anchor; with showFace true (or Command:show), shows and highlights it in the IDE.")]
    public Task<LandOutcome> Land(
        string anchor,
        bool showFace = false,
        CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        if (BracketResolveBoundary.TryParseNav(anchor, out NavResolveAxes nav, out _))
        {
            string command = (nav.Command ?? string.Empty).Trim().ToLowerInvariant();
            bool invite = showFace || command == "show";
            string? targetWindow = string.IsNullOrWhiteSpace(nav.Go) ? null : ResolveToolWindow(nav.Go);

            if (!string.IsNullOrWhiteSpace(nav.File))
            {
                CodeEditResolveAxes navAxes = new(nav.File, nav.Member, nav.Line, nav.Line);
                return await LandFileAsync(nav.File, anchor, navAxes, targetWindow, invite, cancel);
            }
            if (targetWindow is not null)
            {
                window.LandOn(null, null, targetWindow, invite);
                return new LandOutcome(true, anchor, null, string.Create(CultureInfo.InvariantCulture, $"tool_window:{targetWindow}"), null, null, invite);
            }
            throw new ArgumentException($"Kind:Nav anchor needs Go: or File: ({anchor})", nameof(anchor));
        }

        if (BracketResolveBoundary.TryParseToAxes(anchor, out CodeEditResolveAxes axes, out _))
        {
            if (string.IsNullOrWhiteSpace(axes.File))
            {
                throw new ArgumentException($"Anchor requires File: ({anchor})", nameof(anchor));
            }
            return await LandFileAsync(axes.File, anchor, axes, null, showFace, cancel);
        }

        throw new ArgumentException($"Invalid anchor '{anchor}'", nameof(anchor));
    });

    [McpServerTool(Name = McpTools.IdeExecuteCommand, Title = "Execute an IDE command"), Description(
        "Runs any registered IDE command or tool by command_id with optional JSON args.")]
    public Task<CallToolResult> IdeExecuteCommand(
        RequestContext<CallToolRequestParams> request,
        string command_id,
        JsonElement? args = null,
        CancellationToken cancel = default)
    {
        if (string.IsNullOrWhiteSpace(command_id))
        {
            throw new ArgumentException("Give command_id to execute", nameof(command_id));
        }
        string trimmed = command_id.Trim();
        if (trimmed.Equals(McpTools.IdeExecuteCommand, StringComparison.Ordinal) || trimmed.Equals(McpTools.CsxRun, StringComparison.Ordinal))
        {
            throw new ArgumentException($"{trimmed} cannot invoke itself", nameof(command_id));
        }
        IDictionary<string, JsonElement> parsed = ReadArgsObject(args);
        if (request.Params?.Arguments is { } topLevel)
        {
            foreach (KeyValuePair<string, JsonElement> kv in topLevel)
            {
                if (!kv.Key.Equals("command_id", StringComparison.Ordinal)
                    && !kv.Key.Equals("args", StringComparison.Ordinal)
                    && !parsed.ContainsKey(kv.Key))
                {
                    parsed[kv.Key] = kv.Value.Clone();
                }
            }
        }
        string? input = args is { ValueKind: JsonValueKind.String } str ? str.GetString()
            : parsed.TryGetValue("input", out JsonElement inner) && inner.ValueKind == JsonValueKind.String ? inner.GetString()
            : null;
        IdeCommandContext context = new(window, this, request, parsed, input);
        return CommandPlane.ExecuteAsync(trimmed, context, cancel);
    }

    [McpServerTool(Name = McpTools.CsxRun, Title = "Run a ScriptableIDE CSX script"), Description(
        "Compiles or runs a C# script against ScriptableIDE globals (mode: run, dry_run, check).")]
    public Task<ScriptReport> CsxRun(
        RequestContext<CallToolRequestParams> request,
        string code,
        string mode = "run",
        CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            throw new ArgumentException("Give CSX source code", nameof(code));
        }
        string normalized = string.IsNullOrWhiteSpace(mode) ? "run" : mode.Trim().ToLowerInvariant();
        if (normalized == "check")
        {
            return await ScriptHost.CheckAsync(code, cancel);
        }
        if (normalized is not ("run" or "dry_run"))
        {
            throw new ArgumentException($"mode must be run, dry_run or check, not '{mode}'", nameof(mode));
        }
        string root = Session.Folder ?? Environment.CurrentDirectory;
        PlanContext plan = new()
        {
            PrimaryRoot = root,
            WorkRoot = root,
            SolutionOrProjectPath = Session.Solution?.Path ?? Session.Workspace?.Filter?.Path,
            PlanId = "cascade-ide",
        };
        ScriptToolBus bus = new((domain, underlying, stepArgs, ct) => DispatchScriptStepAsync(request, domain, underlying, stepArgs, ct))
        {
            IsDryRun = normalized == "dry_run",
        };
        try
        {
            return await ScriptHost.RunAsync(code, bus, plan, normalized, cancel);
        }
        finally
        {
            bus.CleanupScratches();
        }
    });

    internal static McpServerTool? FindTool(string commandId) =>
        McpHost.Tools.FirstOrDefault(t => t.ProtocolTool.Name.Equals(commandId, StringComparison.Ordinal));

    internal static IDictionary<string, JsonElement> ReadArgsObject(JsonElement? args)
    {
        if (args is null || args.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined or JsonValueKind.String)
        {
            return new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        }
        if (args.Value.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("args must be a JSON object", nameof(args));
        }
        Dictionary<string, JsonElement> map = new(StringComparer.Ordinal);
        foreach (JsonProperty prop in args.Value.EnumerateObject())
        {
            map[prop.Name] = prop.Value.Clone();
        }
        return map;
    }

    private async Task<LandOutcome> LandFileAsync(
        string file,
        string wire,
        CodeEditResolveAxes axes,
        [IdentifierOf(typeof(ToolWindowIds))] string? toolWindowId,
        bool showFace,
        CancellationToken cancel)
    {
        string full = Resolve(file, changes: false);
        OpenDocument document = await TextualAsync(file, cancel);
        ResolvedAnchor resolved = AnchorResolver.Resolve(document.Path, document.Language, document.Text.Snapshot, wire, axes);
        if (window.LandOn(full, resolved.Range, toolWindowId, showFace) is { } problem)
        {
            throw new InvalidOperationException(problem.English);
        }
        return new LandOutcome(
            true,
            wire,
            Relative(document.Path),
            resolved.Detail,
            resolved.LineStart,
            resolved.LineEnd,
            showFace);
    }

    private static string ResolveToolWindow(string raw)
    {
        string key = raw.Trim();
        return ToolWindowIds.All.FirstOrDefault(id => id.Equals(key, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException($"Unknown tool window '{raw}'", nameof(raw));
    }

    private async Task<string> DispatchScriptStepAsync(
        RequestContext<CallToolRequestParams> outer,
        string domain,
        string underlying,
        IReadOnlyDictionary<string, JsonElement> stepArgs,
        CancellationToken cancel)
    {
        string commandId = MapScriptTool(domain, underlying);
        if (Beside && McpTools.Untrusted.TryGetValue(commandId, out string? untrusted) && !Session.Trusted)
        {
            throw new InvalidOperationException(untrusted);
        }
        Dictionary<string, JsonElement> translated = TranslateScriptArgs(FindTool(commandId), stepArgs);
        IdeCommandContext context = new(window, this, outer, translated, null);
        CallToolResult result = await CommandPlane.ExecuteAsync(commandId, context, cancel);
        string text = string.Join('\n', result.Content.OfType<TextContentBlock>().Select(b => b.Text));
        if (result.IsError == true)
        {
            throw new InvalidOperationException(text);
        }
        if (TryAsStepResponseJson(text))
        {
            return text;
        }
        object? payload = TryParseJson(text) ?? (object?)text;
        return StepResponse.Success($"ide.{commandId}", data: payload).ToJson();
    }

    private static Dictionary<string, JsonElement> TranslateScriptArgs(
        McpServerTool? target,
        IReadOnlyDictionary<string, JsonElement> stepArgs)
    {
        if (target is null || JsonMembers.Object(target.ProtocolTool.InputSchema, "properties") is not { } schemaProps)
        {
            return stepArgs.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        }
        HashSet<string> allowed = [.. schemaProps.EnumerateObject().Select(p => p.Name)];
        Dictionary<string, JsonElement> result = new(StringComparer.Ordinal);
        foreach ((string key, JsonElement value) in stepArgs)
        {
            if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            {
                continue;
            }
            if (allowed.Contains(key))
            {
                result[key] = value.Clone();
                continue;
            }
            string? alias = key switch
            {
                "file_path" or "target_path" or "workspace_path" => "path",
                "new_name" => "newName",
                "end_line" => "endLine",
                "end_column" => "endColumn",
                "query" when !allowed.Contains("query") && allowed.Contains("text") => "text",
                _ => null,
            };
            if (alias is not null && allowed.Contains(alias) && !result.ContainsKey(alias))
            {
                result[alias] = value.Clone();
            }
        }
        return result;
    }

    private static bool TryAsStepResponseJson(string text)
    {
        string trimmed = text.TrimStart();
        if (!trimmed.StartsWith('{'))
        {
            return false;
        }
        try
        {
            using JsonDocument doc = JsonDocument.Parse(trimmed);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && JsonMembers.Value(doc.RootElement, "ok") is not null
                && JsonMembers.Text(doc.RootElement, "kind") is not null;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static JsonElement? TryParseJson(string text)
    {
        string trimmed = text.TrimStart();
        if (trimmed.Length == 0 || (trimmed[0] != '{' && trimmed[0] != '['))
        {
            return null;
        }
        try
        {
            using JsonDocument doc = JsonDocument.Parse(trimmed);
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string MapScriptTool(string domain, string underlying) => (domain, underlying) switch
    {
        (_, "roslyn_get_diagnostics") => McpTools.Diagnostics,
        (_, "roslyn_get_document_symbols") => McpTools.Outline,
        (_, "roslyn_find_usages") => McpTools.Usages,
        (_, "roslyn_rename") => McpTools.Rename,
        (_, "roslyn_format_document") => McpTools.Format,
        (_, "roslyn_apply_code_action") => McpTools.ApplyCodeAction,
        (_, "roslyn_code_actions") => McpTools.CodeActions,
        (_, "build_start") => McpTools.Build,
        (_, "test_start") => McpTools.TestsRun,
        (_, "debug_launch") => McpTools.DebugStart,
        (_, "debug_step_over") => McpTools.DebugStep,
        (_, "debug_bp_add") => McpTools.BreakpointSet,
        (_, "git_status") => McpTools.VcsStatus,
        (_, "git_log") => McpTools.VcsLog,
        (_, "git_commit") => McpTools.VcsCommit,
        _ => underlying,
    };
}

public sealed record LandOutcome(
    bool Ok,
    string Anchor,
    string? Path,
    string Detail,
    int? LineStart,
    int? LineEnd,
    bool ShowFace);
