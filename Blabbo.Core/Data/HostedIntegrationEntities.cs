namespace Blabbo.Core.Data;

public sealed class HostedIntegration
{
    // This database value is also used by installations created before the rename.
    public const string ManagedHistory = "AgentDock";
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid AccountId { get; set; }
    public Guid AgentId { get; set; }
    public Guid? ConnectionId { get; set; }
    public string Name { get; set; } = "";
    public string HistoryMode { get; set; } = "Host";
    public string CredentialMode { get; set; } = "Stored";
    public string? WorkspaceArgument { get; set; }
    public string AllowedToolsJson { get; set; } = "[]";
    public bool PageContextEnabled { get; set; }
    public bool Enabled { get; set; } = true;
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

public sealed class HostedIntegrationKey
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid IntegrationId { get; set; }
    public string Name { get; set; } = "";
    public byte[] KeyHash { get; set; } = [];
    public DateTime CreatedUtc { get; set; }
    public DateTime? RevokedUtc { get; set; }
}
