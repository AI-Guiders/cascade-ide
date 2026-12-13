using System.Text.Json;
using AIGuiders.Platform.Execution.CommandPlane;
using AIGuiders.Platform.Execution.CommandPlane.Commands;
using AIGuiders.Platform.IntermediateRepresentation.Command;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Passenger.App.Docking;
using AttentionDisplayRole = AIGuiders.Platform.Modeling.Presentation.AttentionDisplayRole;

namespace Passenger.App.Mcp;

/// <summary>Execution context for a command dispatched through <see cref="IdeCommandPlane"/>.</summary>
internal sealed class IdeCommandContext(
    MainWindow window,
    PassengerTools tools,
    RequestContext<CallToolRequestParams> request,
    IDictionary<string, JsonElement> arguments,
    string? input) : ICommandContext
{
    public MainWindow Window { get; } = window;
    public PassengerTools Tools { get; } = tools;
    public RequestContext<CallToolRequestParams> Request { get; } = request;
    public IDictionary<string, JsonElement> Arguments { get; } = arguments;
    public string? Input { get; } = input;
    public CallToolResult? Result { get; set; }
}

/// <summary>Unified <see cref="PlatformCommandRegistry{TContext}"/> combining IDE tools and <see cref="ActionRegistry"/>
/// actions behind one <c>ide_execute_command</c> dispatch surface.</summary>
internal sealed class IdeCommandPlane
{
    private readonly PlatformCommandRegistry<IdeCommandContext> registry = new();
    private readonly Dictionary<string, CommandDescriptor> descriptors = new(StringComparer.OrdinalIgnoreCase);

    public IdeCommandPlane(MainWindow window)
    {
        foreach (McpServerTool tool in McpHost.Tools)
        {
            string id = tool.ProtocolTool.Name;
            if (id.Equals(McpTools.IdeExecuteCommand, StringComparison.Ordinal) || id.Equals(McpTools.CsxRun, StringComparison.Ordinal))
            {
                continue;
            }
            ToolCommand command = new(tool);
            Register(command, builder => builder
                .Domain("ide")
                .Object("tool")
                .Intent(id)
                .Path(id)
                .Help(tool.ProtocolTool.Description)
                .RequiresDestructiveConfirm(ConnectedTool.Asks(tool.ProtocolTool)));
        }

        foreach (IdeAction action in window.Actions.All)
        {
            if (registry.Contains(action.Id) || McpTools.Covered.ContainsKey(action.Id))
            {
                continue;
            }
            ActionCommand command = new(action.Id);
            Register(command, builder => builder
                .Domain("ide")
                .Object("action")
                .Intent(action.Id)
                .Path(action.Id)
                .Group(action.Group.English)
                .Help(action.Title.English)
                .RequiresDestructiveConfirm(true));
        }
    }

    private static readonly Dictionary<string, string> CatalogToolAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["build_solution_ui"] = McpTools.Build,
        ["build_structured"] = McpTools.Build,
        ["run_tests"] = McpTools.TestsRun,
        ["run_affected_tests"] = McpTools.TestsRun,
        ["debug_launch"] = McpTools.DebugStart,
        ["debug_stop"] = McpTools.Stop,
        ["git_commit"] = McpTools.VcsCommit,
        ["git_status"] = McpTools.VcsStatus,
        ["git_log"] = McpTools.VcsLog,
        ["open_file"] = McpTools.Open,
        ["search_workspace_text"] = McpTools.FindInFiles,
        ["get_current_file_diagnostics"] = McpTools.Diagnostics,
        ["get_ide_state"] = McpTools.Workspace,
    };

    public PlatformCommandRegistry<IdeCommandContext> Registry => registry;

    internal static string ResolveToolAlias(string commandId) =>
        CatalogToolAliases.TryGetValue(commandId, out string? mapped) ? mapped : commandId;

    public bool TryGetDescriptor(string commandId, out CommandDescriptor? descriptor) =>
        descriptors.TryGetValue(ResolveCommandId(commandId), out descriptor);

    public async Task<CallToolResult> ExecuteAsync(string commandId, IdeCommandContext context, CancellationToken cancel)
    {
        if (commandId.Equals("show_pfd_region_panel", StringComparison.OrdinalIgnoreCase)
            || commandId.Equals("toggle_pfd_region_expanded", StringComparison.OrdinalIgnoreCase))
        {
            await UiThread.InvokeAsync(() =>
            {
                context.Window.Dock.ActivateDisplayRole(AttentionDisplayRole.Pfd);
                return true;
            });
            return new CallToolResult { Content = [new TextContentBlock { Text = "OK" }] };
        }
        if (commandId.Equals("toggle_mfd_region_expanded", StringComparison.OrdinalIgnoreCase))
        {
            await UiThread.InvokeAsync(() =>
            {
                context.Window.Dock.ActivateDisplayRole(AttentionDisplayRole.Mfd);
                return true;
            });
            return new CallToolResult { Content = [new TextContentBlock { Text = "OK" }] };
        }

        string resolved = ResolveCommandId(commandId);
        if (!registry.TryGet(resolved, out IPlatformCommand<IdeCommandContext>? command) || command is null)
        {
            throw new ArgumentException($"Unknown command '{commandId}'", nameof(commandId));
        }
        CommandOutcome outcome = await command.ExecuteAsync(context, cancel);
        if (!outcome.Success)
        {
            throw new InvalidOperationException(outcome.Error ?? $"Command '{commandId}' failed");
        }
        return context.Result ?? new CallToolResult { Content = [new TextContentBlock { Text = "OK" }] };
    }

    private string ResolveCommandId(string commandId)
    {
        if (registry.Contains(commandId))
        {
            return commandId;
        }
        string toolAlias = ResolveToolAlias(commandId);
        if (registry.Contains(toolAlias))
        {
            return toolAlias;
        }
        if (CascadeChordHost.TryMapCommandIdToActionId(commandId, out string actionId) && registry.Contains(actionId))
        {
            return actionId;
        }
        return commandId;
    }

    private void Register(IPlatformCommand<IdeCommandContext> command, Action<CommandDescriptorBuilder> configure)
    {
        registry.RegisterCatalog(command, configure);
        CommandDescriptorBuilder builder = CommandDescriptors.Describe(command.CommandId);
        configure(builder);
        descriptors[command.CommandId] = builder.Build();
    }

    private sealed class ToolCommand(McpServerTool tool) : IPlatformCommand<IdeCommandContext>
    {
        public string CommandId => tool.ProtocolTool.Name;

        public bool CanExecute(IdeCommandContext context) => context is not null;

        public async ValueTask<CommandOutcome> ExecuteAsync(IdeCommandContext context, CancellationToken cancellationToken = default)
        {
            RequestContext<CallToolRequestParams> child = new(
                context.Request.Server,
                context.Request.JsonRpcRequest,
                new CallToolRequestParams
                {
                    Name = tool.ProtocolTool.Name,
                    Arguments = context.Arguments,
                })
            {
                MatchedPrimitive = tool,
            };
            context.Result = await tool.InvokeAsync(child, cancellationToken);
            return CommandOutcome.Ok();
        }
    }

    private sealed class ActionCommand(string actionId) : IPlatformCommand<IdeCommandContext>
    {
        public string CommandId => actionId;

        public bool CanExecute(IdeCommandContext context) => context is not null;

        public async ValueTask<CommandOutcome> ExecuteAsync(IdeCommandContext context, CancellationToken cancellationToken = default)
        {
            string result = await context.Tools.IdeAction(actionId, context.Input, cancellationToken);
            context.Result = new CallToolResult { Content = [new TextContentBlock { Text = result }] };
            return CommandOutcome.Ok();
        }
    }
}
