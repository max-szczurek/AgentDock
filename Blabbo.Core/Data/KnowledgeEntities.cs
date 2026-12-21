namespace Blabbo.Core.Data;

// The website pilot has one public source per library. Bedrock owns the indexed content.
public sealed class KnowledgeLibrary
{
    public Guid AccountId { get; set; }
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public string Name { get; set; } = "";
    public string SeedUrl { get; set; } = "";
    public int CrawlDepth { get; set; }
    public DateTime PermissionConfirmedUtc { get; set; }
    public string State { get; set; } = "New";
    public string? KnowledgeBaseId { get; set; }
    public string? DataSourceId { get; set; }
    public string? IngestionJobId { get; set; }
    public Guid? SyncRequestId { get; set; }
    public DateTime? LastSyncAttemptUtc { get; set; }
    public DateTime? LastSuccessfulSyncUtc { get; set; }
    public string? Failure { get; set; }
    public DateTime? LeaseUntilUtc { get; set; }
    public DateTime UsageDayUtc { get; set; }
    public int RetrievalCount { get; set; }
    public byte[] Version { get; set; } = [];
}

public sealed class AgentKnowledgeLibrary
{
    public Guid AccountId { get; set; }
    public Guid AgentId { get; set; }
    public Guid LibraryId { get; set; }
    public Guid? VisitorGrantId { get; set; }
}
