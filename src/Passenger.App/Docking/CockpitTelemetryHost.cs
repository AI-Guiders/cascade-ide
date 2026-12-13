using System.Globalization;
using AIGuiders.Platform.Execution.Cockpit.Channels.EnvironmentReadiness;
using AIGuiders.Platform.Execution.Cockpit.Channels.EnvironmentReadiness.ComputingUnits;
using AIGuiders.Platform.Execution.Cockpit.Channels.IdeHealth;
using AIGuiders.Platform.Execution.Cockpit.Channels.IdeHealth.ComputingUnits;
using AIGuiders.Platform.Execution.Cockpit.Channels.Primitives;
using AIGuiders.Platform.Execution.Cockpit.DataAcquisition;
using AIGuiders.Platform.Execution.Cockpit.DataBus;
using AIGuiders.Platform.Execution.Cockpit.Transport;
using AIGuiders.Platform.Modeling.Cockpit.DataBus;
using Passenger.App.CSharp;
using Passenger.App.Debugging;
using Passenger.App.Editors;
using Passenger.App.Run;
using Passenger.App.Testing;
using Passenger.App.Vcs;

namespace Passenger.App.Docking;

/// <summary>External Cockpit telemetry host: attaches DAL listeners (<see cref="IDataAcquisition"/>) to Passenger's
/// session controllers without touching their internals, feeds <see cref="InMemoryDataBus"/> +
/// <see cref="BoundedIngressBus{TEvent}"/>, and computes <see cref="IdeHealthOutputSnapshot"/> and
/// <see cref="EnvironmentReadinessSnapshot"/>.</summary>
public sealed class CockpitTelemetryHost : IDataAcquisition, IDisposable
{
    private readonly InMemoryDataBus dataBus = new(asynchronousDispatch: false);
    private readonly BoundedIngressBus<IngressEvent> ingressBus = new();
    private readonly IdeHealthSnapshotUnit healthUnit;
    private readonly List<Action> unbind = [];
    private string? activeSolutionOrProject;
    private IdeHostStateChanged latestIdeHost = IdeHostStateChanged.Empty;
    private bool disposed;

    public CockpitTelemetryHost(EditorArea editors)
    {
        healthUnit = new IdeHealthSnapshotUnit(dataBus);
        CodeCenter = new CodeCenterDocumentTracker(editors);
        Health = IdeHealthOutputComposer.Compose(healthUnit.Build(IdeHealthChannelContext.Default));
    }

    public IDataBus DataBus => dataBus;

    public BoundedIngressBus<IngressEvent> IngressBus => ingressBus;

    public CodeCenterDocumentTracker CodeCenter { get; }

    public IdeHealthOutputSnapshot Health { get; private set; }

    public IReadOnlyList<AnnunciatorLampItem> ReadinessRows { get; private set; } = [];

    public event EventHandler<IdeHealthOutputSnapshot>? HealthChanged;

    public void Bind(ProjectSession session, BuildRunController buildRun)
    {
        if (disposed)
        {
            return;
        }
        UnbindSession();

        EventHandler<BuildOutcome> onBuildFinished = (_, outcome) =>
        {
            int? exitCode = outcome.Status switch
            {
                BuildStatus.Succeeded => 0,
                BuildStatus.Failed => 1,
                _ => null,
            };
            bool? succeeded = outcome.Status switch
            {
                BuildStatus.Succeeded => true,
                BuildStatus.Failed or BuildStatus.NotStarted or BuildStatus.Stopped => false,
                _ => null,
            };
            PublishAndRefresh("build", "finished", new BuildStateChanged(false, exitCode, succeeded));
        };
        EventHandler<string> onBuildLine = (_, _) =>
        {
            if (buildRun.IsBuilding)
            {
                PublishAndRefresh("build", "started", new BuildStateChanged(true, null, null));
            }
        };
        buildRun.BuildFinished += onBuildFinished;
        session.Builder.Line += onBuildLine;
        unbind.Add(() =>
        {
            buildRun.BuildFinished -= onBuildFinished;
            session.Builder.Line -= onBuildLine;
        });

        EventHandler onTests = (_, _) => PublishTests(session.Tests);
        EventHandler<RunSummary> onTestsRan = (_, _) => PublishTests(session.Tests);
        session.Tests.Changed += onTests;
        session.Tests.BusyChanged += onTests;
        session.Tests.Ran += onTestsRan;
        unbind.Add(() =>
        {
            session.Tests.Changed -= onTests;
            session.Tests.BusyChanged -= onTests;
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

        EventHandler onWorkspace = (_, _) => PublishStartupProject(session);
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
            EventHandler<Core.Words> onCSharpStopped = (_, _) => PublishIdeHost(csharp);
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
        PublishTests(session.Tests);
        PublishDebug(session.Debug);
        PublishGit(session.Vcs);
        PublishAndRefresh("build", "bind", new BuildStateChanged(buildRun.IsBuilding, null, null));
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

    private void PublishTests(TestController tests)
    {
        string summary = tests.Summary.English;
        PublishAndRefresh("tests", "state", new TestsStateChanged(summary, 0));
    }

    private void PublishDebug(DebugController debug)
    {
        DebugSession? active = debug.Session;
        bool hasActive = debug.IsDebugging || active is not null;
        bool stopped = active?.State == DebugState.Paused;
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
        PublishAndRefresh("debug", "state", new DebugStateChanged(snapshot));
    }

    private void PublishGit(VcsController vcs)
    {
        if (vcs.Repository is null)
        {
            PublishAndRefresh("git", "none", new GitStateChanged("Git: —", "GIT · —"));
            return;
        }
        string branch = string.IsNullOrWhiteSpace(vcs.Branch) ? "HEAD" : vcs.Branch;
        int changes = vcs.Changes.Count;
        string line = changes > 0 ? string.Create(CultureInfo.InvariantCulture, $"Git: {branch} ({changes})") : $"Git: {branch}";
        string shortLine = changes > 0 ? string.Create(CultureInfo.InvariantCulture, $"GIT · {branch} · {changes}") : $"GIT · {branch}";
        PublishAndRefresh("git", "status", new GitStateChanged(line, shortLine));
    }

    private void PublishStartupProject(ProjectSession session)
    {
        string projectPath = session.Configurations.Chosen?.Project
            ?? session.Workspace?.Solution?.Path
            ?? session.Projects.FirstOrDefault()?.Path
            ?? session.Folder
            ?? string.Empty;
        activeSolutionOrProject = string.IsNullOrWhiteSpace(projectPath) ? null : projectPath;
        PublishAndRefresh("workspace", "startup", new StartupProjectPathChanged(projectPath));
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
