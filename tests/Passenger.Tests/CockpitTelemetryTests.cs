using AIGuiders.Platform.Execution.Cockpit.Channels.EnvironmentReadiness;
using AIGuiders.Platform.Execution.Cockpit.Channels.IdeHealth;
using AIGuiders.Platform.Modeling.CodeCenter;
using AIGuiders.Platform.Modeling.Cockpit.DataBus;
using AIGuiders.Platform.Modeling.Core.Identity;
using AIGuiders.Platform.Modeling.Graphs;
using AIGuiders.Platform.Modeling.Ide.Session;
using AIGuiders.Platform.Modeling.Paths;
using Avalonia.Headless.XUnit;
using Microsoft.FSharp.Core;
using Passenger.App;
using Passenger.App.Docking;
using Passenger.Vcs;

namespace Passenger.Tests;

/// <summary>External Cockpit DataBus (pure F# domain events), IdeHealth/EnvironmentReadiness channels,
/// <see cref="CockpitSessionGraphHost"/> (<c>Modeling.Ide.Session</c>, <c>Modeling.Graphs</c>, <c>CommitGraph</c>,
/// <c>RevisionLedger</c> + <c>GitPin</c>), and CodeCenter <see cref="DocumentSession"/> tracking.</summary>
public sealed class CockpitTelemetryTests
{
    [AvaloniaFact]
    public void Cockpit_telemetry_tracks_pure_domain_DataBus_IdeHealth_and_CodeCenter_DocumentSession()
    {
        string folder = TestFolders.Create("cockpit-telemetry-");
        string file = Path.Combine(folder, "Program.cs");
        File.WriteAllText(file, "int x = 1;\n");
        MainWindow window = Ui.OpenFolder(folder, languageServer: false);
        try
        {
            CockpitTelemetryHost telemetry = window.CockpitTelemetry;
            Assert.True(telemetry.IngressBus.Published > 0);
            Assert.Equal(4, telemetry.Health.Segments.Count);

            // Publishing pure domain F# DataBus events updates IdeHealth segments synchronously without DAL string formatting.
            AIGuiders.Platform.Modeling.Core.Identity.ProjectId pid =
                AIGuiders.Platform.Modeling.Core.Identity.ProjectIdModule.create(LogicalPath.Create(file));
            telemetry.DataBus.Publish(new StartupProjectEvent(FSharpOption<AIGuiders.Platform.Modeling.Core.Identity.ProjectId>.Some(pid)));
            telemetry.DataBus.Publish(new BuildStatusEvent(BuildHealthStatus.NewBuildSucceeded(FSharpOption<int>.Some(0))));
            telemetry.DataBus.Publish(new TestsStatusEvent(TestRunStatus.NewTestsPassed(12, 12)));
            telemetry.DataBus.Publish(new GitStatusEvent(GitWorkingTreeStatus.NewDirty(
                BranchNameModule.create("main"),
                1,
                FSharpOption<Identity<GitCommit, Sha256>>.None)));

            IdeHealthOutputSnapshot composed = telemetry.SnapshotHealth();
            Assert.Contains(composed.Segments, s => s.Source == IdeHealthSource.Build && s.LineText.Contains("last OK", StringComparison.Ordinal));
            Assert.Contains(composed.Segments, s => s.Source == IdeHealthSource.Tests && s.LineText.Contains("12 passed", StringComparison.Ordinal));
            Assert.Contains(composed.Segments, s => s.Source == IdeHealthSource.Git && s.LineText == "Git: main (1)");

            // Opening and editing a C# document tracks CodeCenter DocumentSession + RevisionLedger.
            Assert.Null(window.OpenFile(file, Passenger.App.Navigation.OpenedAs.Whole));
            Ui.Settle();

            Assert.NotNull(window.EditorArea.Active);
            DocumentSession? session = telemetry.CodeCenter.SessionOf(window.EditorArea.Active);
            Assert.NotNull(session);
            Assert.Equal(0, session!.Revision);
            Assert.NotEmpty(session.AvailableProjections());

            long ledgerBefore = telemetry.SessionGraph.Ledger.NextRevision;
            Typing.Replace(window, "int x = 1;", "int x = 2;");
            Ui.Settle();

            DocumentSession? updated = telemetry.CodeCenter.SessionOf(window.EditorArea.Active);
            Assert.NotNull(updated);
            Assert.True(updated!.Revision >= 1);
            Assert.Equal("int x = 2;\n", updated.ProjectText());
            Assert.True(telemetry.SessionGraph.Ledger.NextRevision > ledgerBefore);
        }
        finally
        {
            window.Close();
            Ui.Settle();
            TestFolders.Delete(folder);
        }
    }

    [AvaloniaFact]
    public void Session_graph_host_projects_SolutionGraph_WorkspaceGraph_and_Git_CommitGraph_with_Mermaid_and_GitPin()
    {
        string folder = TestFolders.Create("cockpit-graphs-");
        try
        {
            File.WriteAllText(Path.Combine(folder, "App.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>\n");
            File.WriteAllText(Path.Combine(folder, "README.md"), "# Demo\n");
            MainWindow window = Ui.OpenFolder(folder, languageServer: false);
            try
            {
                CockpitSessionGraphHost graphHost = window.CockpitTelemetry.SessionGraph;
                Assert.NotNull(graphHost.WorkspaceGraph);
                Assert.True(graphHost.ProjectGraph.NodeCount >= 1);
                Assert.NotEmpty(graphHost.TopologicalProjectOrder());
                Assert.NotEmpty(graphHost.PackProjectGrid());
                Assert.Contains("flowchart", graphHost.ToSolutionMermaid(), StringComparison.Ordinal);

                // Project Git CommitGraph DAG + GitPin onto Modeling.Graphs + Mermaid.
                CommitInfo root = new("aaaa1111bbbb2222cccc3333dddd4444eeee5555", [], "Author", "a@b.c", DateTimeOffset.UnixEpoch, [], "init");
                CommitInfo head = new("1111aaaa2222bbbb3333cccc4444dddd5555eeee", [root.Hash], "Author", "a@b.c", DateTimeOffset.UnixEpoch.AddMinutes(1), ["HEAD -> main"], "feat");
                graphHost.RefreshGit([head, root], head);

                Assert.Equal(2, graphHost.GitCommitRows.Count);
                Assert.Equal(2, graphHost.GitGraph.NodeCount);
                Assert.Equal(1, graphHost.GitGraph.EdgeCount);
                Assert.True(FSharpOption<Identity<GitCommit, Sha256>>.get_IsSome(graphHost.CurrentGitPin.Commit));
                Assert.Contains("feat", graphHost.ToGitMermaid(), StringComparison.Ordinal);
            }
            finally
            {
                window.Close();
                Ui.Settle();
            }
        }
        finally
        {
            TestFolders.Delete(folder);
        }
    }

    [AvaloniaFact]
    public async Task Cockpit_telemetry_builds_EnvironmentReadiness_rows()
    {
        string folder = TestFolders.Create("cockpit-er-");
        MainWindow window = Ui.OpenFolder(folder, languageServer: false);
        try
        {
            EnvironmentReadinessSnapshot snapshot = await window.CockpitTelemetry.RefreshReadinessAsync(isMcpStdioHost: false);
            Assert.NotEmpty(snapshot.Rows);
            Assert.Contains(snapshot.Rows, r => r.Id == EnvironmentReadinessCellIds.DevToolsSection);
            Assert.Contains(snapshot.Rows, r => r.Id == EnvironmentReadinessCellIds.CSharpLsp);
            Assert.Contains(snapshot.Rows, r => r.Id == EnvironmentReadinessCellIds.DotnetSdk);
        }
        finally
        {
            window.Close();
            Ui.Settle();
            TestFolders.Delete(folder);
        }
    }
}
