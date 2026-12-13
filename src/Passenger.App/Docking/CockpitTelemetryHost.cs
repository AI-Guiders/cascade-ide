using AIGuiders.Platform.Execution.Cockpit.Channels.EnvironmentReadiness;
using AIGuiders.Platform.Execution.Cockpit.Channels.EnvironmentReadiness.ComputingUnits;
using AIGuiders.Platform.Execution.Cockpit.Channels.IdeHealth;
using AIGuiders.Platform.Execution.Cockpit.Channels.IdeHealth.ComputingUnits;
using AIGuiders.Platform.Execution.Cockpit.Channels.Primitives;
using AIGuiders.Platform.Execution.Cockpit.DataAcquisition;
using AIGuiders.Platform.Execution.Cockpit.DataBus;
using AIGuiders.Platform.Execution.Cockpit.Transport;
using AIGuiders.Platform.Modeling.Cockpit.DataBus;
using AIGuiders.Platform.Modeling.Core.Identity;
using Microsoft.FSharp.Core;
using Passenger.App.CSharp;
using Passenger.App.Debugging;
using Passenger.App.Editors;
using Passenger.App.Run;
using Passenger.App.Testing;
using Passenger.App.Vcs;
using Passenger.Core;
using Passenger.Vcs;

namespace Passenger.App.Docking;

/// <summary>External Cockpit telemetry host: attaches DAL listeners (<see cref="IDataAcquisition"/>) to Passenger's
/// session controllers without touching their internals, publishes pure F# domain events to <see cref="InMemoryDataBus"/> +
/// <see cref="BoundedIngressBus{TEvent}"/>, computes <see cref="IdeHealthOutputSnapshot"/> and
/// <see cref="EnvironmentReadinessSnapshot"/>, and hosts <see cref="CockpitSessionGraphHost"/>.</summary>
public sealed class CockpitTelemetryHost : IDataAcquisition, IDisposable
{
    private readonly InMemoryDataBus dataBus = new(asynchronousDispatch: false);
    private readonly BoundedIngressBus<IngressEvent> ingressBus = new();
    private readonly IdeHealthSnapshotUnit healthUnit;
    private readonly List<Action> unbind = [];
    private string? activeSolutionOrProject;
    private IdeHostStateChanged latestIdeHost = IdeHostStateChanged.Empty;
    private int gitEpoch;
    private bool lastSuggestedBuildRunning;
    private bool lastSuggestedTestsRunning;
    private bool lastSuggestedDebugPaused;
    private bool disposed;

    public CockpitTelemetryHost(EditorArea editors)
    {
        healthUnit = new IdeHealthSnapshotUnit(dataBus);
        CodeCenter = new CodeCenterDocumentTracker(editors);
        SessionGraph = new CockpitSessionGraphHost();
        CodeCenter.SessionUpdated += (_, update) => SessionGraph.RecordDocumentRevision(update.Document, update.Session);
        Health = IdeHealthOutputComposer.Compose(healthUnit.Build(IdeHealthChannelContext.Default));
    }

    public IDataBus DataBus => dataBus;

    public BoundedIngressBus<IngressEvent> IngressBus => ingressBus;

    public CodeCenterDocumentTracker CodeCenter { get; }

    public CockpitSessionGraphHost SessionGraph { get; }

    public IdeHealthOutputSnapshot Health { get; private set; }

    public IReadOnlyList<AnnunciatorLampItem> ReadinessRows { get; private set; } = [];

    public event EventHandler<IdeHealthOutputSnapshot>? HealthChanged;

    public event EventHandler<string>? SuggestedMfdPage;

    public void Bind(ProjectSession session, BuildRunController buildRun)
    {
        if (disposed)
        {
            return;
        }
        UnbindSession();

        EventHandler<BuildOutcome> onBuildFinished = (_, outcome) =>
        {
            lastSuggestedBuildRunning = false;
            BuildHealthStatus status = outcome.Status switch
            {
                BuildStatus.Succeeded => BuildHealthStatus.NewBuildSucceeded(FSharpOption<int>.Some(0)),
                BuildStatus.Failed => BuildHealthStatus.NewBuildFailed(FSharpOption<int>.Some(1)),
                BuildStatus.Stopped or BuildStatus.NotStarted => BuildHealthStatus.NewBuildFailed(FSharpOption<int>.None),
                _ => BuildHealthStatus.BuildIdle,
            };
            PublishAndRefresh("build", "finished", new BuildStatusEvent(status));
            if (outcome.Status == BuildStatus.Failed)
            {
                SuggestedMfdPage?.Invoke(this, ToolWindowIds.Build);
            }
        };
        EventHandler<string> onBuildLine = (_, _) =>
        {
            if (buildRun.IsBuilding)
            {
                PublishAndRefresh("build", "started", new BuildStatusEvent(BuildHealthStatus.BuildRunning));
                if (!lastSuggestedBuildRunning)
                {
                    lastSuggestedBuildRunning = true;
                    SuggestedMfdPage?.Invoke(this, ToolWindowIds.Build);
                }
            }
        };
        buildRun.BuildFinished += onBuildFinished;
        session.Builder.Line += onBuildLine;
        unbind.Add(() =>
        {
            buildRun.BuildFinished -= onBuildFinished;
            session.Builder.Line -= onBuildLine;
        });

        EventHandler onTestsBusy = (_, _) => PublishTests(session.Tests, summary: null);
        EventHandler<RunSummary> onTestsRan = (_, summary) => PublishTests(session.Tests, summary);
        session.Tests.Changed += onTestsBusy;
        session.Tests.BusyChanged += onTestsBusy;
        session.Tests.Ran += onTestsRan;
        unbind.Add(() =>
        {
            session.Tests.Changed -= onTestsBusy;
            session.Tests.BusyChanged -= onTestsBusy;
            session.Tests.Ran -= onTestsRan;
        });

        EventHandler onDebugState = (_, _) => PublishDebug(session.Debug);
        EventHandler<DebugSession> onDebugStopped = (_, _) => PublishDebug(session.Debug);
        session.Debug.StateChanged += onDebugState;
        session.Debug.TabsChanged += onDebugState;
        session.Debug.Stopped += onDebugStopped;
        unbind.Add(() =>
        {
            session.Debug.StateChanged -= onDebugState;
            session.Debug.TabsChanged -= onDebugState;
            session.Debug.Stopped -= onDebugStopped;
        });

        EventHandler onVcsChanged = (_, _) => PublishGit(session.Vcs);
        session.Vcs.Changed += onVcsChanged;
        unbind.Add(() => session.Vcs.Changed -= onVcsChanged);

        EventHandler onWorkspace = (_, _) =>
        {
            PublishStartupProject(session);
            SessionGraph.RefreshWorkspace(session);
        };
        session.WorkspaceChanged += onWorkspace;
        session.Configurations.Changed += onWorkspace;
        unbind.Add(() =>
        {
            session.WorkspaceChanged -= onWorkspace;
            session.Configurations.Changed -= onWorkspace;
        });

        if (session.CSharp is { } csharp)
        {
            EventHandler onCSharp = (_, _) => PublishIdeHost(csharp);
            EventHandler<Words> onCSharpStopped = (_, _) => PublishIdeHost(csharp);
            csharp.StateChanged += onCSharp;
            csharp.ProjectsLoaded += onCSharp;
            csharp.Stopped += onCSharpStopped;
            unbind.Add(() =>
            {
                csharp.StateChanged -= onCSharp;
                csharp.ProjectsLoaded -= onCSharp;
                csharp.Stopped -= onCSharpStopped;
            });
            PublishIdeHost(csharp);
        }
        else
        {
            PublishAndRefresh("lsp", "idle", IdeHostStateChanged.Empty);
        }

        PublishStartupProject(session);
        SessionGraph.RefreshWorkspace(session);
        PublishTests(session.Tests, summary: null);
        PublishDebug(session.Debug);
        PublishGit(session.Vcs);
        PublishAndRefresh("build", "bind", new BuildStatusEvent(buildRun.IsBuilding ? BuildHealthStatus.BuildRunning : BuildHealthStatus.BuildIdle));
    }

    public async Task<EnvironmentReadinessSnapshot> RefreshReadinessAsync(
        bool isMcpStdioHost,
        CancellationToken cancellationToken = default)
    {
        EnvironmentReadinessChannelContext channel = new(
            new EnvironmentReadinessSettings(null),
            activeSolutionOrProject,
            latestIdeHost,
            IsMcpStdioHost: isMcpStdioHost,
            ActiveAiProvider: null);
        EnvironmentReadinessCSharpProbeOptions csharpOptions = new(
            InProcessRoslynEnabled: true,
            InProcessRoslynDetail: "Roslyn language server + Passenger.Roslyn.Extension.");
        EnvironmentReadinessSnapshot snapshot = await EnvironmentReadinessSnapshotUnit.BuildCoreAsync(
            new EnvironmentReadinessSnapshotUnit.Input(channel, csharpOptions, "Optional agent-notes TOML config."),
            cancellationToken).ConfigureAwait(false);
        ReadinessRows = snapshot.Rows;
        return snapshot;
    }

    public IdeHealthOutputSnapshot SnapshotHealth()
    {
        Health = IdeHealthOutputComposer.Compose(healthUnit.Build(IdeHealthChannelContext.Default));
        return Health;
    }

    public IReadOnlyList<AnnunciatorLampItem> HealthLamps()
    {
        List<AnnunciatorLampItem> lamps = [];
        foreach (IdeHealthSegment segment in Health.Segments)
        {
            (string shortLabel, string title) = segment.Source switch
            {
                IdeHealthSource.Build => ("BLD", "Build"),
                IdeHealthSource.Tests => ("TST", "Tests"),
                IdeHealthSource.Debug => ("DBG", "Debug"),
                IdeHealthSource.Git => ("GIT", "Git"),
                _ => ("SYS", segment.Source.ToString()),
            };
            AnnunciatorLampLevel level = ClassifySegmentLevel(segment);
            lamps.Add(new AnnunciatorLampItem(shortLabel, title, segment.LineText, level, shortLabel));
        }
        return lamps;
    }

    private static AnnunciatorLampLevel ClassifySegmentLevel(IdeHealthSegment segment)
    {
        string text = segment.LineText;
        if (segment.IsBuildRunning
            || text.Contains("running", StringComparison.OrdinalIgnoreCase))
        {
            return AnnunciatorLampLevel.Advisory;
        }
        if (text.Contains("fail", StringComparison.OrdinalIgnoreCase)
            || text.Contains("error", StringComparison.OrdinalIgnoreCase))
        {
            return AnnunciatorLampLevel.Critical;
        }
        if (segment.Source == IdeHealthSource.Debug && text.Contains("pause", StringComparison.OrdinalIgnoreCase))
        {
            return AnnunciatorLampLevel.Caution;
        }
        if (segment.Source == IdeHealthSource.Git && text.Contains('(', StringComparison.Ordinal))
        {
            return AnnunciatorLampLevel.Advisory;
        }
        return AnnunciatorLampLevel.Ok;
    }

    public void RecordIngress(string source, string? cmdLine, string? verb) =>
        ingressBus.TryPublish(new IngressEvent(source, cmdLine, verb, DateTimeOffset.UtcNow));

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }
        disposed = true;
        UnbindSession();
        CodeCenter.Dispose();
        healthUnit.Dispose();
        dataBus.Dispose();
        ingressBus.Dispose();
    }

    private void UnbindSession()
    {
        foreach (Action dispose in unbind)
        {
            dispose();
        }
        unbind.Clear();
    }

    private void PublishTests(TestController tests, RunSummary? summary)
    {
        TestRunStatus status;
        if (tests.IsBusy)
        {
            status = TestRunStatus.TestsRunning;
            if (!lastSuggestedTestsRunning)
            {
                lastSuggestedTestsRunning = true;
                SuggestedMfdPage?.Invoke(this, ToolWindowIds.Tests);
            }
        }
        else if (summary is { Outcomes.Count: > 0 })
        {
            lastSuggestedTestsRunning = false;
            int passed = summary.Outcomes.Count(o => o.State == TestState.Passed);
            int failed = summary.Outcomes.Count(o => o.State == TestState.Failed);
            int total = summary.Outcomes.Count;
            status = failed > 0
                ? TestRunStatus.NewTestsFailed(failed, passed, total)
                : TestRunStatus.NewTestsPassed(passed, total);
            if (failed > 0)
            {
                SuggestedMfdPage?.Invoke(this, ToolWindowIds.Tests);
            }
        }
        else
        {
            lastSuggestedTestsRunning = false;
            status = TestRunStatus.TestsIdle;
        }
        PublishAndRefresh("tests", "state", new TestsStatusEvent(status));
    }

    private void PublishDebug(DebugController debug)
    {
        DebugSession? active = debug.Session;
        bool hasActive = debug.IsDebugging || active is not null;
        bool stopped = active?.State == DebugState.Paused;
        DebugHealthStatus status = AIGuiders.Platform.Modeling.Cockpit.Channels.IdeHealth.classifyDebug(hasActive, stopped, 0, 0);
        DebugSessionSnapshot snapshot = new(
            hasActive,
            stopped,
            string.Empty,
            0,
            string.Empty,
            [],
            [],
            [],
            0);
        PublishAndRefresh("debug", "state", new DebugStatusEvent(status, snapshot));
        if (stopped && !lastSuggestedDebugPaused)
        {
            lastSuggestedDebugPaused = true;
            SuggestedMfdPage?.Invoke(this, ToolWindowIds.Debug);
        }
        else if (!stopped)
        {
            lastSuggestedDebugPaused = false;
        }
    }

    private void PublishGit(VcsController vcs)
    {
        if (vcs.Repository is not { } repo)
        {
            gitEpoch++;
            SessionGraph.RefreshGit([], null);
            PublishAndRefresh("git", "none", new GitStatusEvent(GitWorkingTreeStatus.NoRepository));
            return;
        }

        BranchName branch = BranchNameModule.create(vcs.Branch);
        PublishGitSnapshot(vcs, branch, "status");

        int epoch = ++gitEpoch;
        IdeErrors.Observe(RefreshGitHistoryAsync(repo, vcs, branch, epoch));
    }

    private async Task RefreshGitHistoryAsync(Git repo, VcsController vcs, BranchName branch, int epoch)
    {
        CommitInfo? head = await repo.HeadAsync();
        IReadOnlyList<CommitInfo> commits = await repo.LogAsync(most: 64);
        UiThread.Post(() =>
        {
            if (disposed || epoch != gitEpoch)
            {
                return;
            }
            SessionGraph.RefreshGit(commits, head);
            PublishGitSnapshot(vcs, branch, "graph");
        });
    }

    private void PublishGitSnapshot(VcsController vcs, BranchName branch, string verb)
    {
        int changes = vcs.Changes.Count;
        FSharpOption<Identity<GitCommit, Sha256>> headOpt = SessionGraph.CurrentGitPin.Commit ?? FSharpOption<Identity<GitCommit, Sha256>>.None;
        GitWorkingTreeStatus status = changes > 0
            ? GitWorkingTreeStatus.NewDirty(branch, changes, headOpt)
            : GitWorkingTreeStatus.NewClean(branch, headOpt);
        PublishAndRefresh("git", verb, new GitStatusEvent(status));
    }

    private void PublishStartupProject(ProjectSession session)
    {
        string? projectPath = session.Configurations.Chosen?.Project
            ?? session.Workspace?.Solution?.Path
            ?? session.Projects.FirstOrDefault()?.Path
            ?? session.Folder;
        activeSolutionOrProject = string.IsNullOrWhiteSpace(projectPath) ? null : projectPath;
        FSharpOption<AIGuiders.Platform.Modeling.Core.Identity.ProjectId> projectOpt =
            string.IsNullOrWhiteSpace(projectPath)
                ? FSharpOption<AIGuiders.Platform.Modeling.Core.Identity.ProjectId>.None
                : FSharpOption<AIGuiders.Platform.Modeling.Core.Identity.ProjectId>.Some(
                    AIGuiders.Platform.Modeling.Core.Identity.ProjectIdModule.fromAbsolute(projectPath));
        PublishAndRefresh("workspace", "startup", new StartupProjectEvent(projectOpt));
    }

    private void PublishIdeHost(CSharpService csharp)
    {
        bool active = csharp.Session is not null;
        latestIdeHost = new IdeHostStateChanged(active, false, active, false);
        PublishAndRefresh("lsp", active ? "active" : "idle", latestIdeHost);
    }

    private void PublishAndRefresh<TEvent>(string source, string verb, TEvent evt)
    {
        RecordIngress(source, typeof(TEvent).Name, verb);
        dataBus.Publish(evt);
        Health = IdeHealthOutputComposer.Compose(healthUnit.Build(IdeHealthChannelContext.Default));
        HealthChanged?.Invoke(this, Health);
    }
}
