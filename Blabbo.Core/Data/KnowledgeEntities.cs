namespace Blabbo.Core.Data;

public sealed class KnowledgeLibrary
{
    public Guid AccountId { get; set; }
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public string Name { get; set; } = "";
    public int SourceSetVersion { get; set; }
    public Guid? ReplacementSourceId { get; set; }
    public List<KnowledgeSource> Sources { get; set; } = [];
    public string State { get; set; } = "New";
    public string? KnowledgeBaseId { get; set; }
    public Guid? SyncRequestId { get; set; }
    public Guid? SyncSourceId { get; set; }
    public DateTime? NextSyncCheckUtc { get; set; }
    public DateTime? LastSyncAttemptUtc { get; set; }
    public DateTime? LastSuccessfulSyncUtc { get; set; }
    public string? Failure { get; set; }
    public DateTime? LeaseUntilUtc { get; set; }
    public DateTime UsageDayUtc { get; set; }
    public int RetrievalCount { get; set; }
    public byte[] Version { get; set; } = [];
}

public sealed class KnowledgeLibraryUsage
{
    public Guid AccountId { get; set; }
    public Guid LibraryId { get; set; }
    public DateTime DayUtc { get; set; }
    public int Requests { get; set; }
}

public sealed class KnowledgeSource
{
    public const string Website = "Website";
    public const string Document = "Document";

    public Guid AccountId { get; set; }
    public Guid LibraryId { get; set; }
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public string Kind { get; set; } = Website;
    public string SeedUrl { get; set; } = "";
    public int CrawlDepth { get; set; }
    public bool CrawlHost { get; set; }
    public string? PublicDocumentUrl { get; set; }
    public bool IsPastedText { get; set; }
    public string? DocumentName { get; set; }
    public string? DocumentKey { get; set; }
    public string? PreviousDocumentKey { get; set; }
    public string? DocumentState { get; set; }
    public DateTime PermissionConfirmedUtc { get; set; }
    public bool VisitorEligible { get; set; }
    public int ApprovalVersion { get; set; }
    public bool SyncQueued { get; set; }
    public DateTime? LastSyncAttemptUtc { get; set; }
    public string? SyncFailure { get; set; }
    public string? DataSourceId { get; set; }
    public string? IngestionJobId { get; set; }
    public DateTime? LastSuccessfulSyncUtc { get; set; }
    public Guid? CompletedSyncRequestId { get; set; }
}

public sealed class AgentKnowledgeLibrary
{
    public Guid AccountId { get; set; }
    public Guid AgentId { get; set; }
    public Guid LibraryId { get; set; }
    public Guid? VisitorGrantId { get; set; }
    public int VisitorSourceSetVersion { get; set; }
    public string? VisitorSourcesJson { get; set; }
    public string? VisitorSourceGrantsJson { get; set; }
}
