using System.Security.Cryptography;
using System.Text;
using AIGuiders.Platform.Execution.Graphs.Mermaid;
using AIGuiders.Platform.Execution.Ide.Session;
using AIGuiders.Platform.Modeling.CodeCenter;
using AIGuiders.Platform.Modeling.Core.Identity;
using AIGuiders.Platform.Modeling.Graphs;
using AIGuiders.Platform.Modeling.Ide.Session;
using AIGuiders.Platform.Modeling.LanguageIntelligence.Relations;
using AIGuiders.Platform.Modeling.Paths;
using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using Passenger.App.Workspace;
using Passenger.Core;
using Passenger.Vcs;
using passengerWorkspace = Passenger.Workspace;

namespace Passenger.App.Docking;

/// <summary>Directed edge inside the typed Git commit DAG (<see cref="CommitInfo"/> child → parent).</summary>
public sealed record CommitGraphEdge(
    Identity<GitCommit, Sha256> Child,
    Identity<GitCommit, Sha256> Parent);

/// <summary>Connects Passenger's <see cref="ProjectSession"/>, <see cref="VcsController"/> (<see cref="CommitGraph"/>),
/// and <see cref="CodeCenterDocumentTracker"/> to <c>Modeling.Ide.Session</c> (<see cref="SolutionGraph"/>,
/// <see cref="WorkspaceGraph"/>, <see cref="RevisionLedger"/>, <see cref="GitPin"/>), <c>Modeling.Graphs</c>
/// (<see cref="GraphTraversal"/>, <see cref="GraphLayout"/>, <see cref="GraphProjection"/>), and
/// <c>Execution.Graphs.Mermaid</c>.</summary>
public sealed class CockpitSessionGraphHost
{
    public CockpitSessionGraphHost()
    {
        SolutionGraph = AIGuiders.Platform.Modeling.Ide.Session.SolutionGraphModule.create(
            LogicalPath.Empty,
            FSharpList<ProjectNode>.Empty,
            FSharpList<Relation>.Empty);
        ProjectGraph = Graph.empty<AIGuiders.Platform.Modeling.Core.Identity.ProjectId, ProjectNode, Relation>();
        GitGraph = Graph.empty<Identity<GitCommit, Sha256>, CommitInfo, CommitGraphEdge>();
        Ledger = RevisionLedgerModule.empty;
        CurrentGitPin = new GitPin(FSharpOption<Identity<GitCommit, Sha256>>.None);
    }

    public SolutionGraph SolutionGraph { get; private set; }

    public WorkspaceGraph? WorkspaceGraph { get; private set; }

    public Graph<AIGuiders.Platform.Modeling.Core.Identity.ProjectId, ProjectNode, Relation> ProjectGraph { get; private set; }

    public Graph<Identity<GitCommit, Sha256>, CommitInfo, CommitGraphEdge> GitGraph { get; private set; }

    public IReadOnlyList<GraphRow> GitCommitRows { get; private set; } = [];

    public RevisionLedger Ledger { get; private set; }

    public GitPin CurrentGitPin { get; private set; }

    public event EventHandler? Changed;

    public void RefreshWorkspace(ProjectSession session)
    {
        SolutionGraph solutionGraph = BuildSolutionGraph(session);
        SolutionGraph = solutionGraph;
        ProjectGraph = BuildProjectGraph(solutionGraph);

        if (session.Folder is { Length: > 0 } folder && Directory.Exists(folder))
        {
            try
            {
                WorkspaceGraph = WorkspaceGraphSources.Load(folder);
            }
            catch (IOException)
            {
                WorkspaceGraph = null;
            }
            catch (UnauthorizedAccessException)
            {
                WorkspaceGraph = null;
            }
        }
        else
        {
            WorkspaceGraph = null;
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void RefreshGit(IReadOnlyList<CommitInfo> commits, CommitInfo? head)
    {
        GitCommitRows = commits.Count > 0 ? CommitGraph.Layout(commits) : [];

        Dictionary<string, Identity<GitCommit, Sha256>> byHash = new(StringComparer.OrdinalIgnoreCase);
        foreach (CommitInfo commit in commits)
        {
            byHash[commit.Hash] = CommitRefOfHash(commit.Hash);
        }

        List<CommitGraphEdge> edges = [];
        foreach (CommitInfo commit in commits)
        {
            Identity<GitCommit, Sha256> child = byHash[commit.Hash];
            foreach (string parentHash in commit.Parents)
            {
                if (byHash.TryGetValue(parentHash, out Identity<GitCommit, Sha256> parent))
                {
                    edges.Add(new CommitGraphEdge(child, parent));
                }
            }
        }

        GitGraph = Graph.create(
            FuncConvert.FromFunc<CommitInfo, Identity<GitCommit, Sha256>>(c => byHash[c.Hash]),
            FuncConvert.FromFunc<CommitGraphEdge, Tuple<Identity<GitCommit, Sha256>, Identity<GitCommit, Sha256>>>(
                e => Tuple.Create(e.Child, e.Parent)),
            commits,
            edges);

        FSharpOption<Identity<GitCommit, Sha256>> headOpt = head is not null
            ? FSharpOption<Identity<GitCommit, Sha256>>.Some(CommitRefOfHash(head.Hash))
            : FSharpOption<Identity<GitCommit, Sha256>>.None;
        CurrentGitPin = new GitPin(headOpt);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void RecordDocumentRevision(OpenDocument document, DocumentSession docSession)
    {
        if (docSession.Revision <= 0)
        {
            return;
        }
        Ledger = RevisionLedgerModule.append(
            InvalidationScope.FileChange,
            TransformClass.NewOther(document.Language.Id),
            SessionPatchModule.empty,
            CurrentGitPin,
            Ledger);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public IReadOnlyList<AIGuiders.Platform.Modeling.Core.Identity.ProjectId> TopologicalProjectOrder()
    {
        FSharpResult<FSharpList<AIGuiders.Platform.Modeling.Core.Identity.ProjectId>, FSharpList<FSharpList<AIGuiders.Platform.Modeling.Core.Identity.ProjectId>>> sorted =
            GraphTraversal.topologicalSort(ProjectGraph);
        return sorted.IsOk ? [.. sorted.ResultValue] : [.. ProjectGraph.Nodes.Keys];
    }

    public IReadOnlyList<GridNode<AIGuiders.Platform.Modeling.Core.Identity.ProjectId>> PackProjectGrid()
    {
        GridLayoutOptions<AIGuiders.Platform.Modeling.Core.Identity.ProjectId> options =
            GraphLayout.defaultGridOptions(FuncConvert.FromFunc<AIGuiders.Platform.Modeling.Core.Identity.ProjectId, string>(
                id => AIGuiders.Platform.Modeling.Core.Identity.ProjectIdModule.path(id).Value));
        return [.. GraphLayout.packGrid(options, ProjectGraph).Values];
    }

    public string ToSolutionMermaid()
    {
        MermaidOptions<AIGuiders.Platform.Modeling.Core.Identity.ProjectId, ProjectNode, Relation> options =
            GraphProjectionOptionsBuilder.CreateMermaid<AIGuiders.Platform.Modeling.Core.Identity.ProjectId, ProjectNode, Relation>(
                nodeLabel: (id, _) => Path.GetFileNameWithoutExtension(AIGuiders.Platform.Modeling.Core.Identity.ProjectIdModule.path(id).Value),
                nodeId: id => AIGuiders.Platform.Modeling.Core.Identity.ProjectIdModule.path(id).Value);
        return GraphProjection.toMermaid(options, ProjectGraph);
    }

    public string ToGitMermaid()
    {
        MermaidOptions<Identity<GitCommit, Sha256>, CommitInfo, CommitGraphEdge> options =
            GraphProjectionOptionsBuilder.CreateMermaid<Identity<GitCommit, Sha256>, CommitInfo, CommitGraphEdge>(
                nodeLabel: (_, commit) => $"{TextCuts.To(commit.Hash, 7, string.Empty)} {commit.Subject}",
                nodeId: id => TextCuts.To(Convert.ToHexString(Sha256Module.bytes(id.carrier)), 12, string.Empty));
        return GraphProjection.toMermaid(options, GitGraph);
    }

    public static Identity<GitCommit, Sha256> CommitRefOfHash(string hash)
    {
        byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes(hash.Trim().ToLowerInvariant()));
        return Identity<GitCommit, Sha256>.NewIdentity(Sha256Module.create(digest));
    }

    private static SolutionGraph BuildSolutionGraph(ProjectSession session)
    {
        string? anchorPath = session.Workspace?.Solution?.Path ?? session.Workspace?.ProjectFile;
        if (!string.IsNullOrWhiteSpace(anchorPath) && File.Exists(anchorPath))
        {
            try
            {
                return DotNetSlnxGraphSources.Load(anchorPath);
            }
            catch (IOException)
            {
                // Fall back to evaluated WorkspaceModel when anchor cannot be read directly.
            }
            catch (InvalidOperationException)
            {
                // Fall back to evaluated WorkspaceModel when anchor isn't an sln/slnx/csproj.
            }
        }

        if (session.Workspace is not { } workspace)
        {
            LogicalPath emptyAnchor = session.Folder is { Length: > 0 } folder ? LogicalPath.Create(folder) : LogicalPath.Empty;
            return AIGuiders.Platform.Modeling.Ide.Session.SolutionGraphModule.create(
                emptyAnchor,
                FSharpList<ProjectNode>.Empty,
                FSharpList<Relation>.Empty);
        }

        List<ProjectNode> nodes = [];
        List<Relation> relations = [];
        Dictionary<string, AIGuiders.Platform.Modeling.Core.Identity.ProjectId> ids = new(StringComparer.OrdinalIgnoreCase);

        foreach (passengerWorkspace.ProjectModel project in workspace.Projects)
        {
            AIGuiders.Platform.Modeling.Core.Identity.ProjectId pid = AIGuiders.Platform.Modeling.Core.Identity.ProjectIdModule.fromAbsolute(project.Path);
            ids[project.Path] = pid;
            ProjectKind kind = project.Path.EndsWith(".fsproj", StringComparison.OrdinalIgnoreCase)
                ? ProjectKind.NewDotNet(new DotNetProject(DotNetLanguage.FSharp))
                : ProjectKind.NewDotNet(new DotNetProject(DotNetLanguage.CSharp));
            nodes.Add(ProjectNodeModule.create(pid, kind, project.Path, ProjectCapabilityCatalog.forKind(kind)));
        }

        foreach (passengerWorkspace.ProjectModel project in workspace.Projects)
        {
            AIGuiders.Platform.Modeling.Core.Identity.ProjectId fromId = ids[project.Path];
            foreach (string reference in project.ProjectReferences)
            {
                if (ids.TryGetValue(reference, out AIGuiders.Platform.Modeling.Core.Identity.ProjectId? toId))
                {
                    relations.Add(new Relation(
                        GraphNodeRef.NewSessionProject(fromId),
                        RelationType.ProjectRef,
                        GraphNodeRef.NewSessionProject(toId),
                        RelationScope.SessionG,
                        RelationAttributesModule.empty));
                }
            }
        }

        LogicalPath anchor = LogicalPath.Create(workspace.Solution?.Path ?? workspace.Folder);
        return AIGuiders.Platform.Modeling.Ide.Session.SolutionGraphModule.create(
            anchor,
            ListModule.OfSeq(nodes),
            ListModule.OfSeq(relations));
    }

    private static Graph<AIGuiders.Platform.Modeling.Core.Identity.ProjectId, ProjectNode, Relation> BuildProjectGraph(SolutionGraph solution)
    {
        List<Relation> projectEdges = [];
        foreach (Relation rel in ListModule.ToSeq(solution.Relations))
        {
            if (rel.Type == RelationType.ProjectRef
                && rel.From is GraphNodeRef.SessionProject
                && rel.To is GraphNodeRef.SessionProject)
            {
                projectEdges.Add(rel);
            }
        }

        return Graph.create(
            FuncConvert.FromFunc<ProjectNode, AIGuiders.Platform.Modeling.Core.Identity.ProjectId>(p => p.Id),
            FuncConvert.FromFunc<Relation, Tuple<AIGuiders.Platform.Modeling.Core.Identity.ProjectId, AIGuiders.Platform.Modeling.Core.Identity.ProjectId>>(r =>
            {
                AIGuiders.Platform.Modeling.Core.Identity.ProjectId from = ((GraphNodeRef.SessionProject)r.From).Item;
                AIGuiders.Platform.Modeling.Core.Identity.ProjectId to = ((GraphNodeRef.SessionProject)r.To).Item;
                return Tuple.Create(from, to);
            }),
            solution.Projects,
            projectEdges);
    }
}
