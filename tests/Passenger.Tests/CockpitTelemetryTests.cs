using AIGuiders.Platform.Execution.Cockpit.Channels.EnvironmentReadiness;
using AIGuiders.Platform.Execution.Cockpit.Channels.IdeHealth;
using AIGuiders.Platform.Modeling.CodeCenter;
using AIGuiders.Platform.Modeling.Cockpit.DataBus;
using Avalonia.Headless.XUnit;
using Passenger.App;
using Passenger.App.Docking;

namespace Passenger.Tests;

/// <summary>External Cockpit DataBus, BoundedIngressBus, IdeHealth/EnvironmentReadiness channels, and CodeCenter
/// <see cref="DocumentSession"/> tracking attached to <see cref="MainWindow"/>.</summary>
public sealed class CockpitTelemetryTests
{
    [AvaloniaFact]
    public void Cockpit_telemetry_tracks_DataBus_IdeHealth_and_CodeCenter_DocumentSession()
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

            // Publishing DataBus events updates IdeHealth segments synchronously.
            telemetry.DataBus.Publish(new BuildStateChanged(false, 0, true));
            telemetry.DataBus.Publish(new TestsStateChanged("12 passed", 0));
            telemetry.DataBus.Publish(new GitStateChanged("Git: main (1)", "GIT · main · 1"));

            IdeHealthOutputSnapshot composed = telemetry.SnapshotHealth();
            Assert.Contains(composed.Segments, s => s.Source == IdeHealthSource.Build && s.LineText.Contains("last OK", StringComparison.Ordinal));
            Assert.Contains(composed.Segments, s => s.Source == IdeHealthSource.Tests && s.LineText.Contains("12 passed", StringComparison.Ordinal));
            Assert.Contains(composed.Segments, s => s.Source == IdeHealthSource.Git && s.LineText.Contains("Git: main (1)", StringComparison.Ordinal));

            // Opening and editing a C# document tracks CodeCenter DocumentSession revisions and projections.
            Assert.Null(window.OpenFile(file, Passenger.App.Navigation.OpenedAs.Whole));
            Ui.Settle();

            Assert.NotNull(window.EditorArea.Active);
            DocumentSession? session = telemetry.CodeCenter.SessionOf(window.EditorArea.Active);
            Assert.NotNull(session);
            Assert.Equal(0, session!.Revision);
            Assert.NotEmpty(session.AvailableProjections());

            Typing.Replace(window, "int x = 1;", "int x = 2;");
            Ui.Settle();

            DocumentSession? updated = telemetry.CodeCenter.SessionOf(window.EditorArea.Active);
            Assert.NotNull(updated);
            Assert.True(updated!.Revision >= 1);
            Assert.Equal("int x = 2;\n", updated.ProjectText());
        }
        finally
        {
            window.Close();
            Ui.Settle();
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
