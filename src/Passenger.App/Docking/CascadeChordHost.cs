using AIGuiders.Platform.Execution.CommandPlane.Binding;
using Avalonia.Controls;
using Avalonia.Input;
using Passenger.App.Mcp;
using Passenger.App.Settings;
using Passenger.Core;
using Passenger.Editor;
using AttentionDisplayRole = AIGuiders.Platform.Modeling.Presentation.AttentionDisplayRole;

namespace Passenger.App.Docking;

/// <summary>Passenger <see cref="MainWindow"/> adapter for <see cref="CascadeChordIntentSession"/>,
/// <see cref="HotkeyTomlLoader"/>, and <see cref="IntentMelodyAliases"/>.</summary>
internal sealed class CascadeChordHost
{
    private static readonly Dictionary<string, string> CommandIdToActionId = new(StringComparer.OrdinalIgnoreCase)
    {
        [McpTools.Build] = AppActions.Build,
        ["build_solution_ui"] = AppActions.Build,
        ["build_structured"] = AppActions.Build,
        ["run_tests"] = AppActions.RunTests,
        ["run_affected_tests"] = AppActions.RunTests,
        [McpTools.DebugAttach] = AppActions.AttachToProcess,
        [McpTools.DebugContinue] = AppActions.Resume,
        ["debug_launch"] = AppActions.Debug,
        ["debug_step_into"] = AppActions.StepInto,
        ["debug_step_out"] = AppActions.StepOut,
        ["debug_step_over"] = AppActions.StepOver,
        ["debug_stop"] = AppActions.Stop,
        ["git_commit"] = AppActions.ShowCommit,
        ["git_push"] = AppActions.Push,
        ["git_status"] = AppActions.ShowGit,
        ["git_log"] = AppActions.ShowGit,
        ["git_diff"] = AppActions.ShowGit,
        ["git_fetch"] = AppActions.ShowGit,
        ["git_pull"] = AppActions.ShowGit,
        ["git_branch"] = AppActions.ShowGit,
        ["focus_editor"] = AppActions.FocusEditor,
        ["save_document"] = AppActions.Save,
        ["open_solution_dialog"] = AppActions.OpenSolution,
        ["open_file_dialog"] = AppActions.GoToFile,
        ["workspace_go_to_file"] = AppActions.GoToFile,
        ["show_terminal_panel"] = AppActions.ShowTerminal,
        ["show_solution_explorer_page"] = AppActions.FocusExplorer,
        ["get_current_file_diagnostics"] = AppActions.ShowProblems,
        ["get_ide_state"] = AppActions.ShowProblems,
        ["show_environment_readiness_page"] = AppActions.ShowProblems,
        ["glass.mfd_workspace_health"] = AppActions.ShowProblems,
        ["toggle_build_output"] = AppActions.ShowBuild,
        ["toggle_git_panel"] = AppActions.ShowGit,
    };

    private readonly MainWindow owner;
    private readonly Action<Words?> showStatus;
    private readonly KeyGesture paletteGesture;
    private readonly KeyGesture rootGesture;
    private readonly CascadeChordIntentSession session;
    private CascadeChordMirrorView? mirrorView;
    private CascadeChordOverlayView? overlayView;
    private CommandArmedStripLampCell? statusLamp;
    private bool resettingRiderPending;

    public CascadeChordHost(MainWindow owner, Action<Words?> showStatus)
    {
        this.owner = owner;
        this.showStatus = showStatus;
        Dictionary<string, string> hotkeys = HotkeyTomlLoader.LoadMergedDictionary();
        paletteGesture = CascadeChordHotkey.ResolvePaletteGesture(hotkeys);
        rootGesture = CascadeChordHotkey.ResolveRootGesture(hotkeys);
        session = new CascadeChordIntentSession(NotifyOverlay, ExecuteCommand);
    }

    public bool IsArmed => session.IsArmed;

    public bool IsSuppressingRiderReset => resettingRiderPending;

    public void AttachChrome(
        CascadeChordMirrorView mirror,
        CascadeChordOverlayView overlay,
        CommandArmedStripLampCell lamp)
    {
        mirrorView = mirror;
        overlayView = overlay;
        statusLamp = lamp;
        overlay.Bind(alias => session.PickSuggestion(alias, () => ResetRiderPending(owner.KeyDispatcher)));
        ShownWords.Set(lamp, ToolTip.TipProperty, WindowWords.PrefixPressed(KeyWords.Of(rootGesture.Key, rootGesture.KeyModifiers)));
        UpdateChrome();
    }

    public static bool TryResolveActionIds(string query, out IReadOnlyList<string> actionIds)
    {
        if (!IntentMelodyAliases.TryGetTail(query, out string tail))
        {
            actionIds = [];
            return false;
        }

        actionIds = [.. IntentMelodyAliases.FilterByTailPrefix(tail)
            .Select(m => CommandIdToActionId.TryGetValue(m.CommandId, out string? actionId) ? actionId : null)
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)];
        return true;
    }

    internal static bool TryResolveMelodyMatches(
        string query,
        ActionRegistry actions,
        out IReadOnlyList<(string Slug, string CommandId, IdeAction Action)> matches)
    {
        if (!IntentMelodyAliases.TryGetTail(query, out string tail))
        {
            matches = [];
            return false;
        }

        List<(string Slug, string CommandId, IdeAction Action)> list = [];
        foreach ((string alias, string commandId) in IntentMelodyAliases.FilterByTailPrefix(tail))
        {
            if (CommandIdToActionId.TryGetValue(commandId, out string? actionId) && actions[actionId] is { } action)
            {
                list.Add((alias, commandId, action));
            }
        }
        matches = list;
        return true;
    }

    public bool HandleKeyDown(
        TopLevel window,
        KeyEventArgs e,
        KeymapDispatcher dispatcher,
        bool popupOpen,
        KeymapPreset preset)
    {
        return session.TryConsumeKeyDown(
            e,
            rootGesture,
            paletteGesture,
            dispatcher,
            popupOpen,
            preset,
            owner.ShowFindAction,
            () => ResetRiderPending(dispatcher));
    }

    public void Disarm() => session.EndIdle();

    public void NotifyArmed() => NotifyOverlay(true);

    internal static bool TryMapCommandIdToActionId(string commandId, out string actionId) =>
        CommandIdToActionId.TryGetValue(commandId, out actionId!);

    private void ResetRiderPending(KeymapDispatcher dispatcher)
    {
        resettingRiderPending = true;
        try
        {
            dispatcher.Reset();
        }
        finally
        {
            resettingRiderPending = false;
        }
    }

    private void NotifyOverlay(bool updateStatusBar)
    {
        UpdateChrome();
        if (!updateStatusBar)
        {
            return;
        }
        if (!session.IsArmed)
        {
            showStatus(null);
            return;
        }
        string detail = session.BuildChoicesHint();
        if (string.IsNullOrEmpty(detail))
        {
            showStatus(null);
            return;
        }
        Words rootWords = KeyWords.Of(rootGesture.Key, rootGesture.KeyModifiers);
        showStatus(WindowWords.PrefixPressed(Words.Joined(" ", rootWords, Words.Code(detail))));
    }

    private void UpdateChrome()
    {
        if (statusLamp is not null)
        {
            statusLamp.IsArmed = session.IsArmed;
        }
        mirrorView?.Update(session.IsArmed, rootGesture, session.MelodyTail, session.ActiveProfileTag);
        if (overlayView is null)
        {
            return;
        }
        if (!session.IsArmed || string.IsNullOrEmpty(session.MelodyTail))
        {
            overlayView.Update(false, paletteGesture, string.Empty, []);
            return;
        }

        IReadOnlyList<CascadeChordOverlaySuggestion> suggestions = BuildSuggestions();
        overlayView.Update(
            true,
            paletteGesture,
            session.MelodyTail,
            suggestions);
    }

    private IReadOnlyList<CascadeChordOverlaySuggestion> BuildSuggestions()
    {
        List<CascadeChordOverlaySuggestion> rows = [];
        foreach ((string alias, string commandId) in IntentMelodyAliases.FilterByTailPrefix(session.MelodyTail))
        {
            if (!ParametricIntentMelody.IsChordEligibleAlias(alias))
            {
                continue;
            }
            bool hasEntry = IntentMelodyCatalog.TryGetRoot(alias, out MelodyRootEntry entry);
            Words title = hasEntry && !string.IsNullOrWhiteSpace(entry.DisplayTitle)
                ? Words.Code(entry.DisplayTitle)
                : CommandIdToActionId.TryGetValue(commandId, out string? actionId) && owner.Actions[actionId] is { } action
                    ? action.Title
                    : Words.Code(commandId);
            string profile = hasEntry
                ? entry.Descriptor.Profile.ToString()
                : nameof(AIGuiders.Platform.Modeling.Command.Melody.MelodyLineProfile.PureByNote);
            bool requiresEnter = IntentMelodyAliases.HasStrictLongerAliasPrefix(alias)
                || ParametricIntentMelody.ChordDefersInstantExecuteForExactAlias(alias);
            rows.Add(new CascadeChordOverlaySuggestion(alias, commandId, title, profile, requiresEnter));
            if (rows.Count >= 16)
            {
                break;
            }
        }
        return rows;
    }

    private void ExecuteCommand(string commandId, int? lineNumber)
    {
        if (lineNumber is int line && (commandId == "select" || commandId == "apply_edit"))
        {
            owner.Editors.CodeEditor?.GoTo(new Passenger.Text.TextPosition(Math.Max(0, line - 1), 0));
            return;
        }

        if (CommandIdToActionId.TryGetValue(commandId, out string? actionId))
        {
            owner.Perform(actionId);
            return;
        }

        switch (commandId)
        {
            case "show_pfd_region_panel" or "toggle_pfd_region_expanded":
                owner.Dock.ActivateDisplayRole(AttentionDisplayRole.Pfd);
                break;
            case "toggle_mfd_region_expanded":
                owner.Dock.ActivateDisplayRole(AttentionDisplayRole.Mfd);
                break;
        }
    }
}
