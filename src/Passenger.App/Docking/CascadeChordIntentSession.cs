using System.Diagnostics;
using AIGuiders.Platform.Execution.CommandPlane.Melody;
using AIGuiders.Platform.Modeling.Notations.Keyboard;
using AIGuiders.Platform.Notations.Keyboard;
using Avalonia.Input;
using Avalonia.Threading;
using Passenger.App.Settings;
using Passenger.Editor;
using MelodyLineProfile = AIGuiders.Platform.Modeling.Command.Melody.MelodyLineProfile;

namespace Passenger.App.Docking;

/// <summary>CascadeChord state machine (ADR 0060 + GUIDERS-ADR-0015/0024): ported from CascadeIDE
/// <c>CascadeChordIntentSession</c>, backed by <see cref="MelodyCaptureStack"/>, <see cref="MelodyChordTreeProjector"/>,
/// and <see cref="MelodyLineProfile"/> (<c>PureByNote</c>, <c>PureByChord</c>, <c>Mixed</c>).</summary>
internal sealed class CascadeChordIntentSession
{
    public const double TimeoutSeconds = 8;

    private enum Phase
    {
        Idle,
        AwaitMelodyTail,
    }

    private readonly Action<bool> notifyOverlayProperties;
    private readonly Action<string, int?> executeChordCommand;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(TimeoutSeconds) };
    private readonly MelodyCaptureStack captureStack = new();
    private readonly List<NormalizedSequenceStep> chordSteps = [];

    private Phase phase = Phase.Idle;
    private string melodyTail = string.Empty;
    private long startedAt;

    public CascadeChordIntentSession(
        Action<bool> notifyOverlayProperties,
        Action<string, int?> executeChordCommand)
    {
        this.notifyOverlayProperties = notifyOverlayProperties;
        this.executeChordCommand = executeChordCommand;
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (phase == Phase.Idle)
            {
                return;
            }
            EndIdle();
        };
    }

    public bool IsArmed => phase != Phase.Idle;

    public string MelodyTail => phase == Phase.AwaitMelodyTail ? melodyTail : string.Empty;

    public string ActiveProfileTag =>
        captureStack.Current?.Profile.ToString() ?? nameof(MelodyLineProfile.PureByNote);

    public void PickSuggestion(string alias, Action resetRiderPending)
    {
        if (phase != Phase.AwaitMelodyTail || string.IsNullOrWhiteSpace(alias))
        {
            return;
        }
        ApplyMelodyTail(alias.Trim().ToLowerInvariant(), resetRiderPending);
    }

    public string BuildChoicesHint()
    {
        if (phase != Phase.AwaitMelodyTail)
        {
            return string.Empty;
        }

        IMelodyGraphCatalog graph = IntentMelodyAliases.GetGraphCatalog();
        MelodyChordTreeProjection projection = MelodyChordTreeProjector.Project(captureStack, graph);
        string choices = string.Join(" ", projection.NextOptions.Take(6).Select(o => o.Label));
        return string.IsNullOrEmpty(melodyTail)
            ? $"({choices})"
            : $"{melodyTail} ({choices})";
    }

    public void BeginRoot()
    {
        phase = Phase.AwaitMelodyTail;
        melodyTail = string.Empty;
        chordSteps.Clear();
        startedAt = Stopwatch.GetTimestamp();
        captureStack.Reset(new MelodyCaptureFrame(IntentMelodyAliases.GetGraphCatalog().RootNodeId, string.Empty, MelodyLineProfile.PureByNote));
        RestartTimer();
        notifyOverlayProperties(false);
    }

    public void EndIdle()
    {
        timer.Stop();
        if (phase == Phase.Idle)
        {
            return;
        }
        phase = Phase.Idle;
        melodyTail = string.Empty;
        chordSteps.Clear();
        captureStack.Reset(new MelodyCaptureFrame(IntentMelodyAliases.GetGraphCatalog().RootNodeId, string.Empty, MelodyLineProfile.PureByNote));
        notifyOverlayProperties(true);
    }

    public bool TryConsumeKeyDown(
        KeyEventArgs e,
        KeyGesture rootGesture,
        KeyGesture paletteGesture,
        KeymapDispatcher dispatcher,
        bool popupOpen,
        KeymapPreset preset,
        Action openPalette,
        Action resetRiderPending)
    {
        if (popupOpen)
        {
            EndIdle();
            return false;
        }

        if (phase == Phase.Idle)
        {
            if (KeyGestureChordMatching.Matches(paletteGesture, e))
            {
                if (e.Key != Key.None && dispatcher.Keymap.ActionFor(new Shortcut(Keystroke.From(e))) is not null)
                {
                    return false;
                }
                openPalette();
                e.Handled = true;
                return true;
            }

            if (preset != KeymapPreset.Emacs
                && !dispatcher.IsPending
                && CascadeChordHotkey.RootGestureMatches(rootGesture, e))
            {
                BeginRoot();
                return false;
            }

            return false;
        }

        if (Stopwatch.GetElapsedTime(startedAt) > TimeSpan.FromSeconds(TimeoutSeconds))
        {
            EndIdle();
            return false;
        }

        if (KeymapDispatcher.IsModifierOnly(e.Key))
        {
            return false;
        }

        if (e.Key == Key.Escape && KeyGestureChordMatching.NormalizeChordModifiers(e.KeyModifiers) == KeyModifiers.None)
        {
            EndIdle();
            dispatcher.Reset();
            e.Handled = true;
            return true;
        }

        if (TryConsumeByChordOrMixedStep(e, dispatcher, resetRiderPending, out bool handledChord))
        {
            return handledChord;
        }

        KeyModifiers mods = KeyGestureChordMatching.NormalizeChordModifiers(e.KeyModifiers);
        if (mods.HasFlag(KeyModifiers.Control) || mods.HasFlag(KeyModifiers.Alt) || mods.HasFlag(KeyModifiers.Meta))
        {
            EndIdle();
            return false;
        }

        // Preserve Rider's plain second strokes on Ctrl+K (e.g. Ctrl+K, C = Comment) before starting a Cascade tail.
        if (melodyTail.Length == 0
            && chordSteps.Count == 0
            && dispatcher.Pending is { } first
            && e.Key != Key.None
            && dispatcher.Keymap.ActionFor(new Shortcut(first, Keystroke.From(e))) is not null)
        {
            EndIdle();
            return false;
        }

        return HandleMelodyKeyDown(e, openPalette, resetRiderPending);
    }

    private bool TryConsumeByChordOrMixedStep(
        KeyEventArgs e,
        KeymapDispatcher dispatcher,
        Action resetRiderPending,
        out bool handled)
    {
        handled = false;
        NormalizedSequenceStep? inputStep = ToNormalizedInputStep(e);
        if (inputStep is null)
        {
            return false;
        }

        int stepIndex = chordSteps.Count;
        List<MelodyRootEntry> matchingEntries = [];
        foreach (MelodyRootEntry entry in IntentMelodyAliases.GetCatalogSnapshot().Roots.Values)
        {
            if (entry.Descriptor.Profile == MelodyLineProfile.PureByNote)
            {
                continue;
            }
            if (entry.NormalizedSequence.Steps.Count <= stepIndex)
            {
                continue;
            }
            bool prefixMatches = true;
            for (int i = 0; i < stepIndex; i++)
            {
                if (!StepsEqual(entry.NormalizedSequence.Steps[i], chordSteps[i]))
                {
                    prefixMatches = false;
                    break;
                }
            }
            if (!prefixMatches)
            {
                continue;
            }
            if (StepsMatch(entry.NormalizedSequence.Steps[stepIndex], inputStep, e))
            {
                matchingEntries.Add(entry);
            }
        }

        if (matchingEntries.Count == 0)
        {
            return false;
        }

        // Don't hijack a Rider chord (e.g. Ctrl+K, Ctrl+J) when starting from empty tail if Rider owns that chord.
        if (stepIndex == 0
            && dispatcher.Pending is { } first
            && e.Key != Key.None
            && dispatcher.Keymap.ActionFor(new Shortcut(first, Keystroke.From(e))) is not null)
        {
            return false;
        }

        resetRiderPending();
        chordSteps.Add(matchingEntries[0].NormalizedSequence.Steps[stepIndex]);
        int nextCount = chordSteps.Count;
        captureStack.Push(new MelodyCaptureFrame(
            IntentMelodyAliases.GetGraphCatalog().RootNodeId,
            string.Join(" ", chordSteps.Select(s => s.ToString())),
            matchingEntries[0].Descriptor.Profile));

        MelodyRootEntry? exact = matchingEntries.FirstOrDefault(m => m.NormalizedSequence.Steps.Count == nextCount);
        bool hasLonger = matchingEntries.Any(m => m.NormalizedSequence.Steps.Count > nextCount);
        if (exact is { CommandId.Length: > 0 } resolved && !hasLonger)
        {
            EndIdle();
            executeChordCommand(resolved.CommandId, null);
            e.Handled = true;
            handled = true;
            return true;
        }

        startedAt = Stopwatch.GetTimestamp();
        RestartTimer();
        notifyOverlayProperties(true);
        e.Handled = true;
        handled = true;
        return true;
    }

    private bool HandleMelodyKeyDown(KeyEventArgs e, Action openPalette, Action resetRiderPending)
    {
        if (e.Key is Key.Enter or Key.Return && e.KeyModifiers == KeyModifiers.None)
        {
            CommitEnterFromMelodyInput();
            e.Handled = true;
            return true;
        }

        if (e.Key == Key.Back && e.KeyModifiers == KeyModifiers.None)
        {
            if (melodyTail.Length > 0)
            {
                captureStack.TryPop(out _);
                ApplyMelodyTail(melodyTail[..^1], resetRiderPending);
            }
            else
            {
                EndIdle();
            }
            e.Handled = true;
            return true;
        }

        if (!CascadeChordMelodyKeyMap.TryMapChordMelodyGlyph(e.Key, e.KeyModifiers, e.PhysicalKey, out char ch))
        {
            EndIdle();
            return false;
        }

        if (melodyTail.Length == 0 && ch == '/')
        {
            EndIdle();
            resetRiderPending();
            openPalette();
            e.Handled = true;
            return true;
        }

        resetRiderPending();
        ApplyMelodyTail(melodyTail + char.ToLowerInvariant(ch), resetRiderPending);
        e.Handled = true;
        return true;
    }

    private void ApplyMelodyTail(string newTail, Action resetRiderPending)
    {
        resetRiderPending();
        IReadOnlyList<(string Alias, string CommandId)> matches =
            [.. IntentMelodyAliases.FilterByTailPrefix(newTail)
                .Where(m => ParametricIntentMelody.IsChordEligibleAlias(m.Alias))];

        (string Alias, string CommandId) exact = matches.FirstOrDefault(
            m => string.Equals(m.Alias, newTail, StringComparison.Ordinal));
        bool hasLonger = IntentMelodyAliases.HasStrictLongerAliasPrefix(newTail);

        if (exact.CommandId is not null
            && !hasLonger
            && newTail.Length > 0
            && !ParametricIntentMelody.ChordDefersInstantExecuteForExactAlias(exact.Alias))
        {
            EndIdle();
            executeChordCommand(exact.CommandId, null);
            return;
        }

        if (matches.Count == 0 && newTail.Length > 0 && !ParametricIntentMelody.IsParametricChordTailPrefix(newTail))
        {
            EndIdle();
            return;
        }

        melodyTail = newTail;
        captureStack.Push(new MelodyCaptureFrame(
            IntentMelodyAliases.GetGraphCatalog().RootNodeId,
            melodyTail,
            MelodyLineProfile.PureByNote));
        startedAt = Stopwatch.GetTimestamp();
        RestartTimer();
        notifyOverlayProperties(true);
    }

    private void CommitEnterFromMelodyInput()
    {
        string melody = melodyTail;
        if (ParametricIntentMelody.TryResolveLineRange(melody, out string lineCmdId, out int startLine, out _))
        {
            EndIdle();
            executeChordCommand(lineCmdId, startLine);
            return;
        }

        if (IntentMelodyAliases.TryResolveExactCommandId(melody) is { Length: > 0 } plain
            && !ParametricIntentMelody.IsParametricMelodyBaseAlias(melody))
        {
            EndIdle();
            executeChordCommand(plain, null);
            return;
        }

        EndIdle();
    }

    private void RestartTimer()
    {
        timer.Stop();
        timer.Start();
    }

    private static readonly (KeyModifiers Avalonia, ChordModifierKeys Platform)[] ModifierMap =
    [
        (KeyModifiers.Control, ChordModifierKeys.Control),
        (KeyModifiers.Alt, ChordModifierKeys.Alt),
        (KeyModifiers.Shift, ChordModifierKeys.Shift),
        (KeyModifiers.Meta, ChordModifierKeys.Meta),
    ];

    private static NormalizedSequenceStep? ToNormalizedInputStep(KeyEventArgs e)
    {
        if (e.Key == Key.None)
        {
            return null;
        }

        KeyModifiers mods = KeyGestureChordMatching.NormalizeChordModifiers(e.KeyModifiers);
        string keySymbol = ChordSemanticNormalizer.NormalizeKeySymbol(e.Key.ToString());
        if (mods == KeyModifiers.None)
        {
            return new NormalizedPlainKeyStep(keySymbol);
        }

        ChordModifierKeys chordMods = ChordModifierKeys.None;
        foreach ((KeyModifiers avalonia, ChordModifierKeys platform) in ModifierMap)
        {
            if (mods.HasFlag(avalonia))
            {
                chordMods |= platform;
            }
        }
        return new NormalizedChordStep(chordMods, keySymbol);
    }

    private static bool StepsEqual(NormalizedSequenceStep a, NormalizedSequenceStep b) => a.Equals(b);

    private static bool StepsMatch(NormalizedSequenceStep expected, NormalizedSequenceStep actual, KeyEventArgs e)
    {
        if (expected.Equals(actual))
        {
            return true;
        }

        if (expected is NormalizedChordStep expectedChord && actual is NormalizedChordStep actualChord
            && expectedChord.Modifiers == actualChord.Modifiers)
        {
            Key qwerty = e.PhysicalKey.ToQwertyKey();
            if (qwerty != Key.None)
            {
                string qwertySymbol = ChordSemanticNormalizer.NormalizeKeySymbol(qwerty.ToString());
                return string.Equals(expectedChord.KeySymbol, qwertySymbol, StringComparison.OrdinalIgnoreCase);
            }
        }
        return false;
    }
}
