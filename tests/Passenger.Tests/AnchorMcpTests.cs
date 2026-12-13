using System.Text.Json;
using ModelContextProtocol.Client;
using Passenger.App;
using Passenger.App.Mcp;

namespace Passenger.Tests;

/// <summary>Checks CascadeIDE's compact <c>lean</c> surface, bracket <c>land</c> (with IDE-owned <c>showFace</c>),
/// <c>ide_execute_command</c> via <see cref="IdeCommandPlane"/>, and <c>csx_run</c>.</summary>
public sealed class AnchorMcpTests : McpRig, IClassFixture<RestoredFolders>
{
    public AnchorMcpTests(RestoredFolders folders)
        : base(folders)
    {
    }

    [Fact]
    public async Task Default_lean_surface_lands_executes_command_plane_and_runs_csx()
    {
        await TakeFolderAsync();
        await using McpClient client = await Start(
            ["--mcp", Folder],
            environment: new() { [McpHost.SurfaceVariable] = null });

        IList<McpClientTool> tools = await Exchange(
            "Listing lean tools",
            TimeSpan.FromMinutes(1),
            cancel => client.ListToolsAsync(cancellationToken: cancel).AsTask());

        string[] names = [.. tools.Select(t => t.Name).Order(StringComparer.Ordinal)];
        string[] expected = [.. McpTools.LeanSurface.Where(n => !McpTools.AttachedOnly.Contains(n)).Order(StringComparer.Ordinal)];
        Assert.Equal(expected, names);

        int bytes = tools.Sum(t => JsonSerializer.Serialize(t.ProtocolTool, ModelContextProtocol.McpJsonUtilities.DefaultOptions).Length);
        Assert.True(bytes < 10_000, $"Lean surface took {bytes} bytes");

        JsonElement symbols = await Call(client, McpTools.IdeExecuteCommand, new()
        {
            ["command_id"] = McpTools.FindSymbol,
            ["args"] = new Dictionary<string, object?> { ["query"] = "Twice" },
        });
        JsonElement first = Assert.Single(symbols.EnumerateArray());
        string? anchor = first.GetProperty("anchor").GetString();
        Assert.False(string.IsNullOrWhiteSpace(anchor));

        JsonElement quietLand = await Call(client, McpTools.Land, new() { ["anchor"] = anchor });
        Assert.True(quietLand.GetProperty("ok").GetBoolean());
        Assert.Equal("Helper.cs", quietLand.GetProperty("path").GetString());
        Assert.False(quietLand.GetProperty("showFace").GetBoolean());

        JsonElement faceLand = await Call(client, McpTools.Land, new() { ["anchor"] = anchor, ["showFace"] = true });
        Assert.True(faceLand.GetProperty("ok").GetBoolean());
        Assert.True(faceLand.GetProperty("showFace").GetBoolean());

        JsonElement panelLand = await Call(client, McpTools.Land, new()
        {
            ["anchor"] = $"[Kind:Nav; Command:show; Go:{ToolWindowIds.Problems}]",
        });
        Assert.True(panelLand.GetProperty("ok").GetBoolean());
        Assert.Equal($"tool_window:{ToolWindowIds.Problems}", panelLand.GetProperty("detail").GetString());
        Assert.True(panelLand.GetProperty("showFace").GetBoolean());

        JsonElement needleLand = await Call(client, McpTools.Land, new()
        {
            ["anchor"] = "[Kind:CodeEdit; File:Helper.cs; Text:return value * 2;]",
            ["showFace"] = true,
        });
        Assert.True(needleLand.GetProperty("ok").GetBoolean());
        Assert.Equal("file+T", needleLand.GetProperty("detail").GetString());

        File.WriteAllText(Path.Combine(Folder, "Notes.txt"), "alpha\nunique target line\nomega\n");
        JsonElement textNeedleLand = await Call(client, McpTools.Land, new()
        {
            ["anchor"] = "[Kind:CodeEdit; File:Notes.txt; Text:unique target line]",
        });
        Assert.True(textNeedleLand.GetProperty("ok").GetBoolean());
        Assert.Equal("line_needle", textNeedleLand.GetProperty("detail").GetString());

        JsonElement ideState = await Call(client, McpTools.IdeExecuteCommand, new()
        {
            ["command_id"] = "get_ide_state",
        });
        Assert.True(ideState.TryGetProperty("folder", out _));

        JsonElement checkReport = await Call(client, McpTools.CsxRun, new()
        {
            ["code"] = "var x = 1 + 2; return x;",
            ["mode"] = "check",
        });
        Assert.True(checkReport.GetProperty("ok").GetBoolean());

        JsonElement runReport = await Call(client, McpTools.CsxRun, new()
        {
            ["code"] = "var diag = await Roslyn.GetDiagnosticsAsync(Plan.PrimaryRoot, \"Helper.cs\"); return diag.Ok;",
            ["mode"] = "run",
        });
        Assert.True(runReport.GetProperty("ok").GetBoolean());
        Assert.Equal("True", runReport.GetProperty("result").GetString());
    }
}
