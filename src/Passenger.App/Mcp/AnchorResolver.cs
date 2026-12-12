using AIGuiders.Platform.Execution.Language.CSharp.Relations;
using AIGuiders.Platform.Execution.Language.Xml.Relations;
using AIGuiders.Platform.Execution.LanguageIntelligence.Relations;
using AIGuiders.Platform.Modeling.LanguageIntelligence.Relations;
using Passenger.Languages;
using Passenger.Text;

namespace Passenger.App.Mcp;

/// <summary>Resolved 1-based anchor location and span inside an editor snapshot for navigation.</summary>
internal readonly record struct ResolvedAnchor(
    string Wire,
    string Detail,
    int LineStart,
    int ColumnStart,
    int LineEnd,
    int ColumnEnd,
    TextRange Range);

/// <summary>Thin editor-snapshot adapter over <see cref="BracketResolveBoundary"/> and <see cref="BracketAnchorRouter"/>.</summary>
internal static class AnchorResolver
{
    private static readonly BracketAnchorRouter Router = new(
    [
        new CSharpBracketAnchorLanguageResolver(),
        new XmlBracketAnchorLanguageResolver(),
    ]);

    public static string? FormatMemberAnchor(string relativePath, string name, int? line = null)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || string.IsNullOrWhiteSpace(name))
        {
            return null;
        }
        CodeEditResolveAxes axes = new(relativePath.Replace('\\', '/'), name.Trim(), line, line);
        return BracketResolveBoundary.TryFormatCodeEdit(axes, out string wire) ? wire : null;
    }

    public static ResolvedAnchor Resolve(string fullPath, Language language, TextSnapshot snapshot, string wire, CodeEditResolveAxes axes)
    {
        string text = snapshot.ToString();
        string? languageId = PlatformLanguageId(language);
        if (Router.TryResolve(fullPath, languageId, text, wire, axes, out AnchorTextResolution resolution, out string detail))
        {
            int start = Math.Clamp(resolution.Range.Start, 0, text.Length);
            int end = Math.Clamp(resolution.Range.End, start, text.Length);
            return new ResolvedAnchor(
                resolution.Wire,
                resolution.Detail,
                resolution.Span.StartLine,
                resolution.Span.StartCol,
                resolution.Span.EndLine,
                resolution.Span.EndCol,
                new TextRange(start, end - start));
        }

        if (!string.IsNullOrWhiteSpace(axes.TextNeedle))
        {
            throw new InvalidOperationException($"Anchor text '{axes.TextNeedle}' failed ({detail}) in {fullPath}");
        }
        throw new InvalidOperationException($"Could not resolve anchor '{wire}' ({detail}) in {fullPath}");
    }

    private static string? PlatformLanguageId(Language language) =>
        language == Language.CSharp ? "csharp"
        : language.Markup == MarkupKind.Xml ? "xml"
        : null;
}
