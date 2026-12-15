using System.Text.Json.Nodes;
using AgentDock.Core.Outbound;

namespace AgentDock.Core.Mcp;

/// <summary>A per-turn credential and fixed arguments supplied by a signed-in host.</summary>
public sealed class HostedMcpTurn(Uri endpoint, string bearerToken, Guid workspace)
{
    private const string WorkspaceArgument = "organization";

    public ConnectionAccess Access { get; } = new(Guid.Empty, endpoint,
        new OutboundCredential("Authorization", "Bearer " + bearerToken), new Dictionary<string, string>(), 25);

    public async Task<TurnToolRegistry> BuildAsync(IMcpGateway gateway, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(Access.TimeoutSeconds));
        var tools = await gateway.ListToolsAsync(Access, timeout.Token);
        var definitions = new List<RegisteredTool>();
        foreach (var tool in tools)
        {
            if (tool.AnnotationsJson is not { } annotations ||
                JsonNode.Parse(annotations)?["readOnlyHint"]?.GetValue<bool>() != true ||
                JsonNode.Parse(tool.InputSchemaJson) is not JsonObject schema ||
                schema["properties"] is not JsonObject properties ||
                !properties.Remove(WorkspaceArgument))
                continue;

            if (schema["required"] is JsonArray required)
            {
                var workspaceField = required.FirstOrDefault(item => item?.GetValue<string>() == WorkspaceArgument);
                if (workspaceField is not null) required.Remove(workspaceField);
            }

            var name = ToolRegistryFactory.ExposedName("inventory", tool.Name);
            definitions.Add(new RegisteredTool(name, tool.Title ?? tool.Name, tool.Description, schema, schema.ToJsonString(),
                Guid.Empty, "Inventory", Guid.Empty, tool.Name, false, IsHosted: true));
        }
        return new TurnToolRegistry(definitions, []);
    }

    public JsonObject Bind(JsonObject input)
    {
        var args = (JsonObject)input.DeepClone();
        args[WorkspaceArgument] = workspace.ToString();
        return args;
    }
}
