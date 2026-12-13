using AIGuiders.Platform.Modeling.CodeCenter;
using Microsoft.FSharp.Core;
using Passenger.App.Editors;
using Passenger.App.Workspace;
using Passenger.Languages;
using Passenger.Text;

namespace Passenger.App.Docking;

/// <summary>External <see cref="DocumentSession"/> tracker over <see cref="EditorArea"/>: binds <c>CodeCenter</c>
/// revisions, partial-parse state, and available projections without modifying <see cref="OpenDocument"/>.</summary>
public sealed class CodeCenterDocumentTracker : IDisposable
{
    private readonly EditorArea editors;
    private readonly Dictionary<OpenDocument, (DocumentSession Session, EventHandler<DocumentChangedEventArgs> Handler)> sessions = [];
    private bool disposed;

    public CodeCenterDocumentTracker(EditorArea editors)
    {
        this.editors = editors;
        editors.Opened += OnOpened;
        editors.Closed += OnClosed;
        foreach (OpenDocument document in editors.Documents)
        {
            Attach(document);
        }
    }

    public int TrackedCount => sessions.Count;

    public event EventHandler<(OpenDocument Document, DocumentSession Session)>? SessionUpdated;

    public DocumentSession? SessionOf(OpenDocument? document) =>
        document is not null && sessions.TryGetValue(document, out (DocumentSession Session, EventHandler<DocumentChangedEventArgs> Handler) entry)
            ? entry.Session
            : null;

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }
        disposed = true;
        editors.Opened -= OnOpened;
        editors.Closed -= OnClosed;
        foreach ((OpenDocument doc, (_, EventHandler<DocumentChangedEventArgs> handler)) in sessions)
        {
            doc.Text.Changed -= handler;
        }
        sessions.Clear();
    }

    private void OnOpened(object? sender, OpenDocument document) => Attach(document);

    private void OnClosed(object? sender, OpenDocument document)
    {
        if (sessions.Remove(document, out (DocumentSession Session, EventHandler<DocumentChangedEventArgs> Handler) entry))
        {
            document.Text.Changed -= entry.Handler;
        }
    }

    private void Attach(OpenDocument document)
    {
        if (disposed || document.OfNoFile || sessions.ContainsKey(document))
        {
            return;
        }
        IDocumentLanguageProfile profile = ProfileFor(document.Language);
        DocumentSession session = DocumentSession.Create(document.Path, document.Text.Snapshot.ToString(), profile, null);
        EventHandler<DocumentChangedEventArgs> handler = (_, _) => Sync(document);
        document.Text.Changed += handler;
        sessions[document] = (session, handler);
        SessionUpdated?.Invoke(this, (document, session));
    }

    private void Sync(OpenDocument document)
    {
        if (disposed || !sessions.TryGetValue(document, out (DocumentSession Session, EventHandler<DocumentChangedEventArgs> Handler) entry))
        {
            return;
        }
        DocumentSession next = entry.Session.SyncFromText(document.Text.Snapshot.ToString());
        sessions[document] = (next, entry.Handler);
        SessionUpdated?.Invoke(this, (document, next));
    }

    private static IDocumentLanguageProfile ProfileFor(Language language)
    {
        SurfaceFamily surface = SurfaceOf(language);
        return surface == SurfaceFamily.PlainLines
            ? new NeutralDocumentLanguageProfile()
            : new RebuildLanguageProfile(
                FuncConvert.FromFunc<string, DocumentSnapshot>(DocumentGraph.emptySnapshot),
                language.Id,
                surface);
    }

    private static SurfaceFamily SurfaceOf(Language language)
    {
        if (language == Language.Markdown)
        {
            return SurfaceFamily.MdBlockAst;
        }
        if (language == Language.Xml || language == Language.Xaml || language == Language.MSBuild)
        {
            return SurfaceFamily.XmlTree;
        }
        if (language == Language.Html)
        {
            return SurfaceFamily.HtmlTree;
        }
        if (language == Language.Yaml)
        {
            return SurfaceFamily.YamlMapping;
        }
        if (language == Language.Sql || language == Language.Cql)
        {
            return SurfaceFamily.SqlScript;
        }
        if (language == Language.CSharp || language == Language.Razor || language == Language.TypeScript
            || language == Language.TypeScriptReact || language == Language.JavaScript || language == Language.GDScript
            || language == Language.Python || language == Language.Code)
        {
            return SurfaceFamily.CodeAst;
        }
        return SurfaceFamily.PlainLines;
    }
}
