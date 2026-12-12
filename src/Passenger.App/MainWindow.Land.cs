using Passenger.Core;
using Passenger.Text;

namespace Passenger.App;

/// <summary>IDE-owned landing onto a file span or tool window, quiet behind the person or invited forward.</summary>
public partial class MainWindow
{
    /// <summary>Opens <paramref name="toolWindowId"/> and/or <paramref name="path"/> at <paramref name="range"/>, leaving
    /// the IDE to place and show them; when <paramref name="showFace"/> is true, invites the person's focus.</summary>
    internal Words? LandOn(string? path, TextRange? range, [IdentifierOf(typeof(ToolWindowIds))] string? toolWindowId, bool showFace)
    {
        if (!showFace)
        {
            if (toolWindowId is { Length: > 0 })
            {
                Dock.ShowBehind(toolWindowId);
            }
            if (path is { Length: > 0 })
            {
                return OpenFile(path, Navigation.OpenedAs.AtPlace);
            }
            return null;
        }

        Words? problem = null;
        AgentAsks.WithFace(() =>
        {
            if (toolWindowId is { Length: > 0 })
            {
                Dock.Show(toolWindowId);
            }
            if (path is { Length: > 0 })
            {
                problem = OpenFile(path, Navigation.OpenedAs.AtPlace);
                if (problem is null && Editors.Active is { } active && PathNames.Same(active.Path, path))
                {
                    TextRange target = range ?? new TextRange(0, 0);
                    Editors.CodeEditor.GoTo(target);
                    if (target.Length > 0)
                    {
                        Editors.CodeEditor.Selections = SelectionSet.Single(new Selection(target.Start, target.End));
                    }
                }
            }
            if (!Unseen && (string.IsNullOrWhiteSpace(toolWindowId) || path is { Length: > 0 }))
            {
                Activate();
            }
        });
        return problem;
    }
}
