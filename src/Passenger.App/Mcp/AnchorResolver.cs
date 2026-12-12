using AIGuiders.Platform.Execution.Language.CSharp.Relations;
using AIGuiders.Platform.Execution.Language.Xml.Relations;
using AIGuiders.Platform.Execution.LanguageIntelligence.Relations;
using Cdp.ScriptableIde;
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

/// <summary>Thin editor-snapshot adapter over platform <see cref="BracketResolveBoundary"/>,
/// <see cref="CSharpBracketAnchorResolve"/>, <see cref="XmlBracketAnchorResolve"/> and <see cref="BracketTextNeedleResolve"/>.</summary>
internal static class AnchorResolver
{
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
        if (language == Language.CSharp
            && CSharpBracketAnchorResolve.TryResolve(fullPath, text, axes, out CSharpBracketAnchorResolve.TextRange csRange, out string csDetail))
        {
            return Build(wire, csDetail, csRange.LineStart, csRange.ColumnStart, csRange.LineEnd, csRange.ColumnEnd, snapshot);
        }
        if (language.Markup == MarkupKind.Xml && !string.IsNullOrWhiteSpace(axes.XmlPath)
            && XmlBracketAnchorResolve.TryResolve(fullPath, text, axes, out XmlBracketAnchorResolve.ResolveResult xmlResult, out string xmlDetail))
        {
            XmlBracketAnchorResolve.TextRange xr = xmlResult.Range;
            return Build(wire, xmlDetail, xr.LineStart, xr.ColumnStart, xr.LineEnd, xr.ColumnEnd, snapshot);
        }
        if (!string.IsNullOrWhiteSpace(axes.TextNeedle))
        {
            BracketLocate.Span needleSpan = new(
                fullPath,
                axes.MemberKey,
                axes.LineStart,
                axes.LineEnd,
                axes.ScopeKind,
                axes.ScopeIndex,
                axes.Role,
                axes.XmlPath,
                axes.Attr,
                TextNeedle: axes.TextNeedle,
                TypeKey: axes.TypeKey);
            if (BracketTextNeedleResolve.TryResolve(fullPath, text, needleSpan, out BracketTextNeedleResolve.ResolveResult needleResult, out string needleDetail))
            {
                return Build(wire, needleDetail, needleResult.LineStart, 1, needleResult.LineEnd, needleResult.LineText.Length + 1, snapshot);
            }
            throw new InvalidOperationException($"Anchor text '{axes.TextNeedle}' failed ({needleDetail}) in {fullPath}");
        }
        if (axes.LineStart is int ls && ls >= 1)
        {
            int lineStart = Math.Clamp(ls, 1, Math.Max(1, snapshot.LineCount));
            int lineEnd = Math.Clamp(axes.LineEnd ?? lineStart, lineStart, Math.Max(1, snapshot.LineCount));
            int endCol = snapshot.GetLineText(lineEnd - 1).TrimEnd('\r').Length + 1;
            return Build(wire, "line", lineStart, 1, lineEnd, endCol, snapshot);
        }
        throw new InvalidOperationException($"Could not resolve anchor '{wire}' in {fullPath}");
    }

    private static ResolvedAnchor Build(string wire, string detail, int ls, int cs, int le, int ce, TextSnapshot snapshot)
    {
        int start = ToOffset(snapshot, ls, cs);
        int end = Math.Max(start, ToOffset(snapshot, le, ce));
        return new ResolvedAnchor(wire, detail, ls, cs, le, ce, new TextRange(start, end - start));
    }

    private static int ToOffset(TextSnapshot snapshot, int oneBasedLine, int oneBasedColumn)
    {
        int line = Math.Clamp(oneBasedLine - 1, 0, Math.Max(0, snapshot.LineCount - 1));
        int lineStart = snapshot.GetLineStart(line);
        int lineLen = snapshot.GetLineText(line).TrimEnd('\r').Length;
        int col = Math.Clamp(oneBasedColumn - 1, 0, lineLen);
        return lineStart + col;
    }
}
