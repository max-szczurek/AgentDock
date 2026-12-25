using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Blabbo.Core.Data;
using Blabbo.Core.Mcp;
using Blabbo.Core.Outbound;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Core.Services;

public sealed class HostedIntegrationInput
{
    public string? Name { get; set; }
    public Guid AgentId { get; set; }
    public Guid? ConnectionId { get; set; }
    public string HistoryMode { get; set; } = "Host";
    public string CredentialMode { get; set; } = "Stored";
    public string? WorkspaceArgument { get; set; }
    public string? AllowedTools { get; set; }
    public bool PageContextEnabled { get; set; }
    public bool Enabled { get; set; } = true;
}

public sealed record HostedIntegrationSave(HostedIntegration? Integration, IReadOnlyList<string> Errors);
public sealed record HostedIntegrationSummary(Guid Id, string Name, string Agent, string HistoryMode, bool Enabled);
public sealed record HostedKeySummary(Guid Id, string Name, DateTime CreatedUtc, DateTime? RevokedUtc);
public sealed record HostedIntegrationAccess(HostedIntegration Integration, Agent Agent, Guid KeyId);

public sealed class HostedIntegrationService(BlabboDbContext db, IConnectionService connections, TimeProvider time)
{
    private const string KeyPrefix = "ad_host_";
    private DateTime Now => time.GetUtcNow().UtcDateTime;

    public async Task<IReadOnlyList<HostedIntegrationSummary>> ListAsync(Guid account, CancellationToken ct) =>
        await (from integration in db.HostedIntegrations.AsNoTracking()
               join agent in db.Agents on integration.AgentId equals agent.Id
               where integration.AccountId == account
               orderby integration.Name, integration.Id
               select new HostedIntegrationSummary(integration.Id, integration.Name, agent.Name,
                   integration.HistoryMode, integration.Enabled)).ToListAsync(ct);

    public Task<HostedIntegration?> GetAsync(Guid account, Guid id, CancellationToken ct) =>
        db.HostedIntegrations.AsNoTracking().SingleOrDefaultAsync(i => i.AccountId == account && i.Id == id, ct);

    public async Task<HostedIntegrationSave> SaveAsync(Guid account, Guid? id, HostedIntegrationInput input, CancellationToken ct)
    {
        var existing = id is Guid integrationId
            ? await db.HostedIntegrations.SingleOrDefaultAsync(i => i.AccountId == account && i.Id == integrationId, ct)
            : null;
        if (id.HasValue && existing is null) return new(null, []);

        var name = input.Name?.Trim() ?? "";
        var workspaceArgument = input.WorkspaceArgument?.Trim();
        var toolNames = (input.AllowedTools ?? "")
            .Split([',', '\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.Ordinal).ToArray();
        var agentId = existing?.AgentId ?? input.AgentId;
        var historyMode = existing?.HistoryMode ?? input.HistoryMode;
        var errors = new List<string>();
        if (name.Length is < 1 or > 100) errors.Add("Enter a name up to 100 characters.");
        if (historyMode is not ("Host" or HostedIntegration.ManagedHistory)) errors.Add("Choose who stores chat history.");
        if (input.CredentialMode is not ("Stored" or "PerTurn")) errors.Add("Choose an MCP credential mode.");
        if (workspaceArgument is { Length: > 128 } || workspaceArgument?.Any(char.IsControl) == true)
            errors.Add("Enter a valid MCP workspace argument up to 128 characters.");
        if (toolNames.Length > 100 || toolNames.Any(t => (t.StartsWith("write:", StringComparison.Ordinal) ? t[6..] : t)
            is { Length: < 1 or > 128 } || t.Any(char.IsControl)))
            errors.Add("Enter up to 100 MCP tool names of up to 128 characters each.");
        if (existing is null && !await db.Agents.AnyAsync(a => a.Id == agentId && a.AccountId == account && a.DeletedUtc == null && a.DraftOfId == null, ct))
            errors.Add("Select one of your agents.");
        if (input.ConnectionId is Guid connectionId)
        {
            var connection = await connections.GetAsync(account, connectionId, ct);
            if (connection?.Kind != "Mcp") errors.Add("Select one of your MCP connections.");
        }
        else if (input.CredentialMode == "PerTurn" || toolNames.Length > 0 || !string.IsNullOrEmpty(workspaceArgument))
        {
            errors.Add("Select an MCP connection before configuring its credentials or tools.");
        }

        if (errors.Count > 0) return new(null, errors);

        var integration = existing ?? new HostedIntegration { AccountId = account, AgentId = agentId,
            HistoryMode = historyMode, CreatedUtc = Now };
        integration.Name = name;
        integration.ConnectionId = input.ConnectionId;
        integration.CredentialMode = input.CredentialMode;
        integration.WorkspaceArgument = string.IsNullOrEmpty(workspaceArgument) ? null : workspaceArgument;
        integration.PageContextEnabled = input.PageContextEnabled;
        integration.AllowedToolsJson = JsonSerializer.Serialize(toolNames);
        integration.Enabled = input.Enabled;
        integration.UpdatedUtc = Now;
        if (existing is null) db.HostedIntegrations.Add(integration);
        await db.SaveChangesAsync(ct);
        return new(integration, []);
    }

    public async Task<IReadOnlyList<HostedKeySummary>> KeysAsync(Guid account, Guid integrationId, CancellationToken ct) =>
        await (from key in db.HostedIntegrationKeys.AsNoTracking()
               join integration in db.HostedIntegrations on key.IntegrationId equals integration.Id
               where integration.AccountId == account && integration.Id == integrationId
               orderby key.CreatedUtc descending, key.Id descending
               select new HostedKeySummary(key.Id, key.Name, key.CreatedUtc, key.RevokedUtc)).ToListAsync(ct);

    public async Task<string?> CreateKeyAsync(Guid account, Guid integrationId, string name, CancellationToken ct) =>
        (await IssueKeyAsync(account, integrationId, name, ct))?.Secret;

    public async Task<(Guid Id, string Secret)?> IssueKeyAsync(Guid account, Guid integrationId, string name, CancellationToken ct)
    {
        if (name.Length is < 1 or > 100 || await GetAsync(account, integrationId, ct) is null) return null;
        var key = new HostedIntegrationKey { IntegrationId = integrationId, Name = name, CreatedUtc = Now };
        var secret = $"{KeyPrefix}{key.Id:N}.{Convert.ToHexString(RandomNumberGenerator.GetBytes(32))}";
        key.KeyHash = Hash(secret);
        db.HostedIntegrationKeys.Add(key);
        await db.SaveChangesAsync(ct);
        return (key.Id, secret);
    }

    public async Task<bool> RevokeKeyAsync(Guid account, Guid integrationId, Guid keyId, CancellationToken ct)
    {
        var existing = await (from key in db.HostedIntegrationKeys
                              join integration in db.HostedIntegrations on key.IntegrationId equals integration.Id
                              where integration.AccountId == account && integration.Id == integrationId && key.Id == keyId
                              select key).SingleOrDefaultAsync(ct);
        if (existing is null) return false;
        existing.RevokedUtc ??= Now;
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<HostedIntegrationAccess?> AuthenticateAsync(Guid integrationId, string secret, CancellationToken ct)
    {
        var separator = KeyPrefix.Length + 32;
        if (secret.Length != separator + 65 || !secret.StartsWith(KeyPrefix, StringComparison.Ordinal) ||
            secret[separator] != '.' || !Guid.TryParseExact(secret.AsSpan(KeyPrefix.Length, 32), "N", out var keyId))
            return null;

        var row = await (from key in db.HostedIntegrationKeys.AsNoTracking()
                         join integration in db.HostedIntegrations on key.IntegrationId equals integration.Id
                         join agent in db.Agents on new { integration.AccountId, Id = integration.AgentId } equals new { agent.AccountId, agent.Id }
                         join account in db.Accounts on integration.AccountId equals account.Id
                         where key.Id == keyId && key.RevokedUtc == null && integration.Id == integrationId &&
                               integration.Enabled && agent.Status == "Enabled" && agent.DeletedUtc == null && account.Status == "Active"
                         select new { key.KeyHash, Integration = integration, Agent = agent }).SingleOrDefaultAsync(ct);
        return row is not null && CryptographicOperations.FixedTimeEquals(row.KeyHash, Hash(secret))
            ? new(row.Integration, row.Agent, keyId) : null;
    }

    public static string[] ToolNames(HostedIntegration integration) =>
        JsonSerializer.Deserialize<string[]>(integration.AllowedToolsJson) ?? [];

    public async Task<HostedMcpTurn?> ResolveToolsAsync(HostedIntegration integration, Guid workspace, string? bearer,
        CancellationToken ct)
    {
        var names = ToolNames(integration).ToHashSet(StringComparer.Ordinal);
        if (integration.ConnectionId is not Guid connectionId)
            return new HostedMcpTurn(null, workspace, null, names);

        var connection = await connections.GetAsync(integration.AccountId, connectionId, ct);
        if (connection?.Kind != "Mcp") return null;

        var access = integration.CredentialMode == "PerTurn"
            ? new ConnectionAccess(connectionId, new Uri(connection.BaseUrl),
                new OutboundCredential("Authorization", "Bearer " + bearer), new Dictionary<string, string>(), connection.TimeoutSeconds)
            : await connections.ResolveAccessAsync(integration.AccountId, connectionId, ct);
        return access is null ? null : new HostedMcpTurn(access, workspace, integration.WorkspaceArgument, names);
    }

    private static byte[] Hash(string secret) => SHA256.HashData(Encoding.UTF8.GetBytes(secret));
}
