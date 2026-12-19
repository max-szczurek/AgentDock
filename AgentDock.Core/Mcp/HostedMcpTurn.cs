using System.Text.Json.Nodes;
using AgentDock.Core.Outbound;

namespace AgentDock.Core.Mcp;

/// <summary>Tool access and fixed workspace arguments for one authenticated host turn.</summary>
public sealed class HostedMcpTurn(ConnectionAccess? access, Guid workspace, string? workspaceArgument,
    IReadOnlySet<string>? allowedTools, bool readOnly = false, IReadOnlySet<string>? turnTools = null)
{
    public HostedMcpTurn(Uri endpoint, string bearerToken, Guid workspace)
        : this(new ConnectionAccess(Guid.Empty, endpoint, new OutboundCredential("Authorization", "Bearer " + bearerToken),
            new Dictionary<string, string>(), 25), workspace, "organization", null) { }

    public ConnectionAccess? Access { get; } = access;

    public HostedMcpTurn AsReadOnly() => new(Access, workspace, workspaceArgument, allowedTools, readOnly: true, turnTools);

    public HostedMcpTurn? Narrow(string[]? names)
    {
        if (names is null) return this;
        if (names.Length > 100 || names.Any(name => name is not { Length: > 0 and <= 128 } ||
            name.Any(char.IsControl) || string.IsNullOrWhiteSpace(name))) return null;

        var requested = names.ToHashSet(StringComparer.Ordinal);
        if (turnTools is not null) requested.IntersectWith(turnTools);
        return new(Access, workspace, workspaceArgument, allowedTools, readOnly, requested);
    }

    public async Task<TurnToolRegistry> BuildAsync(IMcpGateway gateway, CancellationToken ct)
    {
        if (Access is not { } connection || allowedTools?.Count == 0 || turnTools?.Count == 0) return TurnToolRegistry.Empty;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(connection.TimeoutSeconds));
        var tools = await gateway.ListToolsAsync(connection, timeout.Token);
        var definitions = new List<RegisteredTool>();
        foreach (var tool in tools)
        {
            if (turnTools is not null && !turnTools.Contains(tool.Name)) continue;
            var write = McpAnnotations.DefaultRequiresConfirmation(tool.AnnotationsJson);
            var entry = write ? "write:" + tool.Name : tool.Name;
            if ((readOnly && write) || (allowedTools is null ? write : !allowedTools.Contains(entry))) continue;
            if (JsonNode.Parse(tool.InputSchemaJson) is not JsonObject schema) continue;

            if (workspaceArgument is { } field)
            {
                if (schema["properties"] is not JsonObject properties || !properties.Remove(field)) continue;
                if (schema["required"] is JsonArray required)
                {
                    var boundField = required.FirstOrDefault(item => item is JsonValue value &&
                        value.TryGetValue<string>(out var text) && text == field);
                    if (boundField is not null) required.Remove(boundField);
                }
            }

            var alias = allowedTools is null ? "inventory" : "hosted";
            var name = ToolRegistryFactory.ExposedName(alias, tool.Name);
            definitions.Add(new RegisteredTool(name, tool.Title ?? tool.Name, tool.Description, schema, schema.ToJsonString(),
                connection.ConnectionId, alias, connection.ConnectionId, tool.Name, false, IsHosted: true, IsHostedWrite: write));
        }
        // A provider can return names that normalize to the same model-facing identifier.
        var unambiguous = definitions.GroupBy(tool => tool.ExposedName, StringComparer.Ordinal)
            .Where(group => group.Count() == 1).Select(group => group.Single());
        return new TurnToolRegistry(unambiguous, []);
    }

    public JsonObject Bind(JsonObject input)
    {
        var args = (JsonObject)input.DeepClone();
        if (workspaceArgument is { } field)
            args[field] = workspace.ToString();
        return args;
    }
}
