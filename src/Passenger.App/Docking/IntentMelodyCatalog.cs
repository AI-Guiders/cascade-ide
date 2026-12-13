using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using AIGuiders.Platform.Execution.CommandPlane.Melody;
using AIGuiders.Platform.IntermediateRepresentation.Melody;
using AIGuiders.Platform.Modeling.Command.Melody;
using AIGuiders.Platform.Modeling.Notations.Keyboard;
using Microsoft.FSharp.Core;
using Passenger.Core;
using Tomlyn;
using Tomlyn.Model;
using MelodyDescriptor = AIGuiders.Platform.IntermediateRepresentation.Melody.MelodyDescriptor;
using MelodyLineProfile = AIGuiders.Platform.Modeling.Command.Melody.MelodyLineProfile;

namespace Passenger.App.Docking;

public enum IntentMelodyShape
{
    Simple,
    Parametric,
}

public enum TailWireKind
{
    SingleRemainder,
    DelimitedSlots,
}

public readonly record struct TailWireClassEntry(string Id, TailWireKind Kind, string[] BetweenSlotsSeparators);

public readonly record struct MelodyRootEntry(
    string Slug,
    string CommandId,
    IntentMelodyShape Shape,
    bool ShowUsageHintIfBareSlug,
    string? TailSignature,
    string? WireClass,
    string? ChordCommit,
    string? PaletteHintSlug,
    string? PaletteUsageHint,
    string? PaletteUsageCategory,
    string? DisplayTitle,
    MelodyDescriptor Descriptor,
    NormalizedKeySequence NormalizedSequence);

public sealed record IntentMelodyCatalogSnapshot(
    IReadOnlyDictionary<string, MelodyRootEntry> Roots,
    IReadOnlyDictionary<string, TailWireClassEntry> TailWireClasses);

/// <summary>TOML DOM loader and trie catalog for <c>intent-catalog.toml</c>, ported from CascadeIDE
/// (<c>IntentMelodyAliases</c> / <c>IntentCatalogLoader</c>) and backed by <see cref="MelodyLinePolicy"/> +
/// <see cref="MelodyStepNotation"/>.</summary>
internal static class IntentMelodyAliases
{
    private const string EmbeddedResource = "Docking/intent-catalog.toml";

    private static readonly TomlSerializerOptions TomlOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    private static readonly Lazy<IntentMelodyBundleState> BundleLazy =
        new(LoadBundle, LazyThreadSafetyMode.ExecutionAndPublication);

    internal sealed class IntentMelodyTomlRoot
    {
        public List<CommandToml>? Command { get; set; }
        public List<TailWireClassToml>? TailWireClass { get; set; }
    }

    internal sealed class CommandToml
    {
        public string? CommandId { get; set; }
        public bool? Enabled { get; set; }
        public string? MelodySlug { get; set; }
        public string? MelodyShape { get; set; }
        public string? MelodyProfile { get; set; }
        public string[]? MelodySteps { get; set; }
        public bool? MelodyShowUsageHintIfBareSlug { get; set; }
        public string? MelodyTailSignature { get; set; }
        public string? MelodyWireClass { get; set; }
        public string? MelodyChordCommit { get; set; }
        public string? MelodyPaletteHintSlug { get; set; }
        public string? MelodyPaletteUsageHint { get; set; }
        public string? MelodyPaletteUsageCategory { get; set; }
        public string? SlashDisplayTitle { get; set; }
    }

    internal sealed class TailWireClassToml
    {
        public string? Id { get; set; }
        public string? Kind { get; set; }
        public string[]? BetweenSlotsAnyOf { get; set; }
    }

    internal sealed record IntentMelodyBundleState(
        Dictionary<string, string> AliasToCommandId,
        IntentMelodyCatalogSnapshot Catalog,
        IMelodyGraphCatalog GraphCatalog);

    private static Dictionary<string, string> AliasToCommandId => BundleLazy.Value.AliasToCommandId;

    internal static IntentMelodyCatalogSnapshot GetCatalogSnapshot() => BundleLazy.Value.Catalog;

    internal static IMelodyGraphCatalog GetGraphCatalog() => BundleLazy.Value.GraphCatalog;

    public static IReadOnlyList<(string Alias, string CommandId)> AllPairs() =>
        [.. AliasToCommandId
            .OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => (kv.Key, kv.Value))];

    public static IReadOnlyList<(string Alias, string CommandId)> FilterByTailPrefix(string tailNormalized)
    {
        if (string.IsNullOrEmpty(tailNormalized))
        {
            return AllPairs();
        }

        List<(string, string)> list = [];
        foreach (KeyValuePair<string, string> kv in AliasToCommandId.OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            if (kv.Key.StartsWith(tailNormalized, StringComparison.Ordinal))
            {
                list.Add((kv.Key, kv.Value));
            }
        }
        return list;
    }

    public static bool TryGetTail(string? raw, out string tailNormalized)
    {
        tailNormalized = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        string t = raw.TrimStart();
        if (t.Length < 2 || char.ToLowerInvariant(t[0]) != 'c' || t[1] != ':')
        {
            return false;
        }

        tailNormalized = t.Length > 2 ? t[2..].Trim().ToLowerInvariant() : string.Empty;
        return true;
    }

    public static string? TryResolveExactCommandId(string tailNormalized)
    {
        if (string.IsNullOrEmpty(tailNormalized))
        {
            return null;
        }

        return AliasToCommandId.TryGetValue(tailNormalized, out string? id) ? id : null;
    }

    public static bool HasStrictLongerAliasPrefix(string tailNormalized)
    {
        if (string.IsNullOrEmpty(tailNormalized))
        {
            return false;
        }

        foreach (string key in AliasToCommandId.Keys)
        {
            if (key.Length > tailNormalized.Length && key.StartsWith(tailNormalized, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    private static IntentMelodyBundleState LoadBundle()
    {
        Dictionary<string, MelodyRootEntry> merged = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, TailWireClassEntry> wireClasses = new(StringComparer.OrdinalIgnoreCase);

        foreach (string text in ReadOverlayTexts())
        {
            IntentMelodyTomlRoot root = ParseIntentCatalogToRoot(text.Trim());
            MergeWireClasses(root, wireClasses);
            MergeCommands(root, merged);
        }

        Dictionary<string, string> commandMap = new(StringComparer.OrdinalIgnoreCase);
        foreach (MelodyRootEntry e in merged.Values.OrderBy(x => x.Slug, StringComparer.Ordinal))
        {
            if (!string.IsNullOrWhiteSpace(e.CommandId))
            {
                commandMap[e.Slug] = e.CommandId;
            }
        }

        IntentMelodyCatalogSnapshot snapshot = new(merged, wireClasses);
        IMelodyGraphCatalog graphCatalog = new CatalogMelodyGraph(snapshot);
        return new IntentMelodyBundleState(commandMap, snapshot, graphCatalog);
    }

    private static List<string> ReadOverlayTexts()
    {
        List<string> texts = [ReadEmbedded(EmbeddedResource)];
        string bundled = Path.Combine(AppContext.BaseDirectory, "IntentMelody", "intent-catalog.toml");
        string user = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CascadeIDE",
            "intent-catalog.toml");

        foreach (string path in new[] { bundled, user })
        {
            if (File.Exists(path))
            {
                try
                {
                    string text = File.ReadAllText(path);
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        texts.Add(text);
                    }
                }
                catch (IOException)
                {
                    // Ignore unreadable optional overlay.
                }
            }
        }
        return texts;
    }

    [VerbatimWords("Internal missing embedded resource diagnostic")]
    private static string ReadEmbedded(string resourceName)
    {
        Assembly assembly = typeof(IntentMelodyAliases).Assembly;
        using Stream stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Missing embedded resource '{resourceName}'.");
        using StreamReader reader = new(stream);
        return reader.ReadToEnd();
    }

    private static IntentMelodyTomlRoot ParseIntentCatalogToRoot(string tomlTrimmed)
    {
        // Tomlyn reflection deserializer fails on [[command]] with nested tables ("Duplicate key 'command'"),
        // so parse explicitly from the TomlTable DOM (ported from CascadeIDE IntentMelodyAliases).
        TomlTable? rootTable = TomlSerializer.Deserialize<TomlTable>(tomlTrimmed, TomlOptions);
        if (rootTable is null)
        {
            return new IntentMelodyTomlRoot();
        }

        return new IntentMelodyTomlRoot
        {
            Command = ReadCommands(rootTable),
            TailWireClass = ReadTailWireClasses(rootTable),
        };
    }

    private static List<CommandToml>? ReadCommands(TomlTable root)
    {
        if (!root.TryGetValue("command", out object? v) || v is not TomlTableArray arr || arr.Count == 0)
        {
            return null;
        }

        List<CommandToml> list = new(arr.Count);
        foreach (object? x in arr)
        {
            if (x is not TomlTable t)
            {
                continue;
            }

            list.Add(new CommandToml
            {
                CommandId = GetString(t, "command_id"),
                Enabled = GetBool(t, "enabled"),
                MelodySlug = GetString(t, "melody_slug"),
                MelodyShape = GetString(t, "melody_shape"),
                MelodyProfile = GetString(t, "melody_profile"),
                MelodySteps = GetStringArray(t, "melody_steps"),
                MelodyShowUsageHintIfBareSlug = GetBool(t, "melody_show_usage_hint_if_bare_slug"),
                MelodyTailSignature = GetString(t, "melody_tail_signature"),
                MelodyWireClass = GetString(t, "melody_wire_class"),
                MelodyChordCommit = GetString(t, "melody_chord_commit"),
                MelodyPaletteHintSlug = GetString(t, "melody_palette_hint_slug"),
                MelodyPaletteUsageHint = GetString(t, "melody_palette_usage_hint"),
                MelodyPaletteUsageCategory = GetString(t, "melody_palette_usage_category"),
                SlashDisplayTitle = ReadSlashDisplayTitle(t),
            });
        }
        return list.Count == 0 ? null : list;
    }

    private static List<TailWireClassToml>? ReadTailWireClasses(TomlTable root)
    {
        if (!root.TryGetValue("tail_wire_class", out object? v) || v is not TomlTableArray arr || arr.Count == 0)
        {
            return null;
        }

        List<TailWireClassToml> list = new(arr.Count);
        foreach (object? x in arr)
        {
            if (x is not TomlTable t)
            {
                continue;
            }

            list.Add(new TailWireClassToml
            {
                Id = GetString(t, "id"),
                Kind = GetString(t, "kind"),
                BetweenSlotsAnyOf = GetStringArray(t, "between_slots_any_of"),
            });
        }
        return list.Count == 0 ? null : list;
    }

    private static void MergeWireClasses(IntentMelodyTomlRoot root, Dictionary<string, TailWireClassEntry> tables)
    {
        foreach (TailWireClassToml row in root.TailWireClass ?? [])
        {
            string? idNorm = row.Id?.Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(idNorm))
            {
                continue;
            }

            TailWireKind kind = (row.Kind ?? string.Empty).Trim().ToLowerInvariant() switch
            {
                "single_remainder" => TailWireKind.SingleRemainder,
                "delimited_slots" => TailWireKind.DelimitedSlots,
                _ => TailWireKind.SingleRemainder,
            };

            string[] seps = kind == TailWireKind.SingleRemainder
                ? []
                : [.. (row.BetweenSlotsAnyOf ?? []).Where(s => s is { Length: 1 }).Distinct(StringComparer.Ordinal)];
            tables[idNorm] = new TailWireClassEntry(idNorm, kind, seps);
        }
    }

    private static void MergeCommands(IntentMelodyTomlRoot root, Dictionary<string, MelodyRootEntry> merged)
    {
        foreach (CommandToml block in root.Command ?? [])
        {
            if (block.Enabled == false)
            {
                continue;
            }

            string? slug = block.MelodySlug?.Trim().ToLowerInvariant();
            string commandId = block.CommandId?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(slug) || string.IsNullOrWhiteSpace(commandId))
            {
                continue;
            }

            IntentMelodyShape shape = string.IsNullOrWhiteSpace(block.MelodyShape)
                ? (string.IsNullOrWhiteSpace(block.MelodyTailSignature) ? IntentMelodyShape.Simple : IntentMelodyShape.Parametric)
                : (string.Equals(block.MelodyShape.Trim(), "parametric", StringComparison.OrdinalIgnoreCase)
                    ? IntentMelodyShape.Parametric
                    : IntentMelodyShape.Simple);

            bool showUsageHint = block.MelodyShowUsageHintIfBareSlug
                ?? (shape == IntentMelodyShape.Parametric
                    && !string.IsNullOrWhiteSpace(block.MelodyTailSignature)
                    && !IntentMelodyTailSemantics.HasUrlSlot(block.MelodyTailSignature)
                    && IntentMelodyTailSemantics.CountDelimitedNumericSlots(block.MelodyTailSignature) >= 2);

            MelodyDescriptor descriptor = BuildMelodyDescriptor(commandId, slug, block);
            if (!MelodyLinePolicy.TryNormalize(descriptor, out MelodyDescriptor normalizedDescriptor, out _)
                || !MelodyStepNotation.TryNormalizeLine(normalizedDescriptor, out NormalizedKeySequence? normalizedSeq, out _)
                || normalizedSeq is null)
            {
                continue;
            }

            merged[slug] = new MelodyRootEntry(
                slug,
                commandId,
                shape,
                showUsageHint,
                NormOptional(block.MelodyTailSignature),
                NormOptional(block.MelodyWireClass),
                NormOptional(block.MelodyChordCommit),
                NormOptional(block.MelodyPaletteHintSlug),
                NormOptional(block.MelodyPaletteUsageHint),
                NormOptional(block.MelodyPaletteUsageCategory),
                NormOptional(block.SlashDisplayTitle),
                normalizedDescriptor,
                normalizedSeq);
        }
    }

    private static MelodyDescriptor BuildMelodyDescriptor(string commandId, string slug, CommandToml block)
    {
        MelodyLineProfile profile = ParseProfile(block.MelodyProfile);
        List<MelodyStep> steps = [];
        if (block.MelodySteps is { Length: > 0 })
        {
            foreach (string rawStep in block.MelodySteps)
            {
                string stepWire = rawStep.Trim();
                if (stepWire.Length == 0)
                {
                    continue;
                }
                MelodyArticulation articulation = stepWire.Contains('+', StringComparison.Ordinal) || stepWire.StartsWith('\u2318')
                    ? MelodyArticulation.ByChord
                    : MelodyArticulation.ByNote;
                steps.Add(new MelodyStep(articulation, stepWire, FSharpOption<string>.None));
            }
            if (string.IsNullOrWhiteSpace(block.MelodyProfile) && steps.Count > 0)
            {
                profile = MelodyLinePolicy.InferProfile(steps);
            }
        }

        return new MelodyDescriptor
        {
            CommandId = commandId,
            Slug = slug,
            Profile = profile,
            Steps = steps,
            Help = string.IsNullOrWhiteSpace(block.MelodyPaletteUsageHint)
                ? null
                : block.MelodyPaletteUsageHint.Trim(),
        };
    }

    private static MelodyLineProfile ParseProfile(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return MelodyLineProfile.PureByNote;
        }
        return raw.Trim().ToLowerInvariant() switch
        {
            "pure_by_chord" or "purebychord" or "by_chord" or "chord" => MelodyLineProfile.PureByChord,
            "mixed" => MelodyLineProfile.Mixed,
            _ => MelodyLineProfile.PureByNote,
        };
    }

    private static string? NormOptional(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static bool? GetBool(TomlTable t, string key) =>
        t.TryGetValue(key, out object? v) && v is bool b ? b : null;

    private static string? GetString(TomlTable t, string key) =>
        t.TryGetValue(key, out object? v) && v is string s ? s : null;

    private static string? ReadSlashDisplayTitle(TomlTable commandTable)
    {
        if (!commandTable.TryGetValue("slash", out object? raw) || raw is not TomlTableArray arr || arr.Count == 0)
        {
            return null;
        }
        if (arr[0] is not TomlTable first)
        {
            return null;
        }
        string? path = GetString(first, "path")?.Trim();
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }
        string[] parts = path.TrimStart('/').Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return null;
        }
        return string.Join(" > ", parts.Select(CapitalizeToken));
    }

    private static string CapitalizeToken(string token) =>
        token.Length == 0 ? string.Empty
        : char.ToUpperInvariant(token[0]) + token[1..];

    private static string[]? GetStringArray(TomlTable t, string key)
    {
        if (!t.TryGetValue(key, out object? v) || v is not TomlArray a || a.Count == 0)
        {
            return null;
        }
        List<string> list = new(a.Count);
        foreach (object? x in a)
        {
            if (x is not string s || s.Length == 0)
            {
                continue;
            }
            if (s.Length == 1 || !string.IsNullOrWhiteSpace(s))
            {
                list.Add(s);
            }
        }
        return list.Count == 0 ? null : [.. list];
    }

    private sealed class CatalogMelodyGraph(IntentMelodyCatalogSnapshot snapshot) : IMelodyGraphCatalog
    {
        private readonly IReadOnlyList<MelodyGraphEdge> rootEdges =
            [.. snapshot.Roots.Values
                .OrderBy(e => e.Slug, StringComparer.Ordinal)
                .Select(e => new MelodyGraphEdge(
                    e.Slug,
                    e.PaletteUsageHint ?? e.CommandId,
                    MelodyGraphNodeKind.Command,
                    e.CommandId,
                    e.Descriptor.Profile.ToString()))];

        public string RootNodeId => "root";

        public bool TryGetEdges(string nodeId, out IReadOnlyList<MelodyGraphEdge> edges)
        {
            if (string.Equals(nodeId, RootNodeId, StringComparison.Ordinal))
            {
                edges = rootEdges;
                return true;
            }
            edges = [];
            return false;
        }
    }
}

public static class IntentMelodyCatalog
{
    public static bool TryGetRoot(string slug, out MelodyRootEntry entry)
    {
        IReadOnlyDictionary<string, MelodyRootEntry> roots = IntentMelodyAliases.GetCatalogSnapshot().Roots;
        string key = slug.Trim().ToLowerInvariant();
        return roots.TryGetValue(key, out entry);
    }

    public static bool TryGetTailWireClass(string wireClassId, out TailWireClassEntry wire)
    {
        string id = wireClassId.Trim().ToLowerInvariant();
        return IntentMelodyAliases.GetCatalogSnapshot().TailWireClasses.TryGetValue(id, out wire);
    }
}

internal static class IntentMelodyTailSemantics
{
    private static readonly Regex IntSlots = new(
        @"<[^>]+?:int>",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex LineNumberSlots = new(
        @"<[^>]+?:(?:ln|linenumber)>",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    internal static int CountDelimitedNumericSlots(string? tailSignature) =>
        (string.IsNullOrEmpty(tailSignature) ? 0 : IntSlots.Count(tailSignature))
        + (string.IsNullOrEmpty(tailSignature) ? 0 : LineNumberSlots.Count(tailSignature));

    internal static bool HasUrlSlot(string? tailSignature) =>
        !string.IsNullOrEmpty(tailSignature)
        && (tailSignature.Contains("<url:url>", StringComparison.OrdinalIgnoreCase)
            || tailSignature.Contains(":url>", StringComparison.OrdinalIgnoreCase));

    internal static bool HasBracketCodeRefSlot(string? tailSignature) =>
        !string.IsNullOrEmpty(tailSignature)
        && (tailSignature.Contains("<code_ref:bracket>", StringComparison.OrdinalIgnoreCase)
            || tailSignature.Contains(":bracket>", StringComparison.OrdinalIgnoreCase));
}

internal static class ParametricIntentMelody
{
    private static readonly ConcurrentDictionary<string, Regex> SeparatorSplitRegexCache = new(StringComparer.Ordinal);

    public static bool IsPaletteOnlyAlias(string alias)
    {
        string a = alias.Trim();
        return !string.IsNullOrWhiteSpace(a)
            && IntentMelodyCatalog.TryGetRoot(a, out MelodyRootEntry e)
            && e.ShowUsageHintIfBareSlug;
    }

    public static bool IsParametricMelodyBaseAlias(string alias) =>
        !string.IsNullOrWhiteSpace(alias)
        && IntentMelodyCatalog.TryGetRoot(alias.Trim(), out MelodyRootEntry e)
        && e.Shape == IntentMelodyShape.Parametric;

    public static bool IsChordEligibleAlias(string alias) =>
        IsParametricMelodyBaseAlias(alias) || !IsPaletteOnlyAlias(alias);

    public static bool IsParametricChordTailPrefix(string tailNormalizedLower)
    {
        if (string.IsNullOrEmpty(tailNormalizedLower))
        {
            return false;
        }

        foreach (MelodyRootEntry e in IntentMelodyAliases.GetCatalogSnapshot().Roots.Values)
        {
            if (e.Shape != IntentMelodyShape.Parametric)
            {
                continue;
            }
            if (string.IsNullOrWhiteSpace(e.WireClass)
                || !IntentMelodyCatalog.TryGetTailWireClass(e.WireClass, out TailWireClassEntry wire))
            {
                continue;
            }

            if (wire.Kind == TailWireKind.SingleRemainder
                && (IntentMelodyTailSemantics.HasUrlSlot(e.TailSignature)
                    || IntentMelodyTailSemantics.HasBracketCodeRefSlot(e.TailSignature)))
            {
                string w = e.Slug;
                if ((tailNormalizedLower.Length <= w.Length && w.StartsWith(tailNormalizedLower, StringComparison.Ordinal))
                    || string.Equals(tailNormalizedLower, w, StringComparison.Ordinal)
                    || tailNormalizedLower.StartsWith(w + ":", StringComparison.Ordinal))
                {
                    return true;
                }
                continue;
            }

            if (wire.Kind == TailWireKind.DelimitedSlots)
            {
                string b = e.Slug;
                if (tailNormalizedLower.Length <= b.Length && b.StartsWith(tailNormalizedLower, StringComparison.Ordinal))
                {
                    return true;
                }
                if (tailNormalizedLower.StartsWith(b, StringComparison.Ordinal)
                    && tailNormalizedLower.Length > b.Length
                    && SeparatorCharAllowed(wire, tailNormalizedLower[b.Length]))
                {
                    return true;
                }
            }
        }
        return false;
    }

    internal static bool ChordDefersInstantExecuteForExactAlias(string exactAlias)
    {
        if (!IntentMelodyCatalog.TryGetRoot(exactAlias.Trim(), out MelodyRootEntry entry)
            || entry.Shape != IntentMelodyShape.Parametric)
        {
            return false;
        }
        string mode = string.IsNullOrWhiteSpace(entry.ChordCommit)
            ? "enter"
            : entry.ChordCommit.Trim().ToLowerInvariant();
        return mode is not "immediate" and not "instant";
    }

    public static bool TryResolveLineRange(string tailNormalized, out string commandId, out int startLine, out int endLine)
    {
        commandId = string.Empty;
        startLine = 0;
        endLine = 0;
        if (string.IsNullOrWhiteSpace(tailNormalized))
        {
            return false;
        }

        string lower = tailNormalized.Trim().ToLowerInvariant();
        foreach (MelodyRootEntry e in IntentMelodyAliases.GetCatalogSnapshot().Roots.Values
            .Where(x => x.Shape == IntentMelodyShape.Parametric && !IntentMelodyTailSemantics.HasUrlSlot(x.TailSignature))
            .OrderByDescending(x => x.Slug.Length))
        {
            if (string.IsNullOrWhiteSpace(e.WireClass)
                || !IntentMelodyCatalog.TryGetTailWireClass(e.WireClass, out TailWireClassEntry wire)
                || wire.Kind != TailWireKind.DelimitedSlots)
            {
                continue;
            }

            if (!lower.StartsWith(e.Slug, StringComparison.Ordinal) || lower.Length <= e.Slug.Length)
            {
                continue;
            }
            if (!SeparatorCharAllowed(wire, lower[e.Slug.Length]))
            {
                continue;
            }

            string remainder = lower[(e.Slug.Length + 1)..].Trim();
            string norm = SeparatorSplitRegex(wire).Replace(remainder, ":").Trim(':');
            string[] parts = norm.Split(':', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length is not (1 or 2))
            {
                continue;
            }
            if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int first) || first < 1)
            {
                continue;
            }
            int second = first;
            if (parts.Length == 2
                && (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out second) || second < 1))
            {
                continue;
            }

            commandId = e.CommandId;
            startLine = Math.Min(first, second);
            endLine = Math.Max(first, second);
            return true;
        }

        return false;
    }

    private static bool SeparatorCharAllowed(TailWireClassEntry wire, char c)
    {
        foreach (string s in wire.BetweenSlotsSeparators)
        {
            if (s.Length == 1 && s[0] == c)
            {
                return true;
            }
        }
        return false;
    }

    private static Regex SeparatorSplitRegex(TailWireClassEntry wire)
    {
        string cacheKey = $"{wire.Id}:{string.Join(",", wire.BetweenSlotsSeparators)}";
        return SeparatorSplitRegexCache.GetOrAdd(cacheKey, _ =>
        {
            string[] escaped = [.. wire.BetweenSlotsSeparators
                .Where(s => !string.IsNullOrEmpty(s))
                .Select(Regex.Escape)
                .Distinct(StringComparer.Ordinal)];
            string inner = string.Join("|", escaped);
            return new Regex($"({inner})+", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        });
    }
}
