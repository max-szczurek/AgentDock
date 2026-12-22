CREATE TABLE dbo.KnowledgeSource (
    AccountId uniqueidentifier NOT NULL,
    LibraryId uniqueidentifier NOT NULL,
    Id uniqueidentifier NOT NULL,
    Kind varchar(16) NOT NULL,
    SeedUrl nvarchar(1024) NOT NULL,
    CrawlDepth int NOT NULL,
    PermissionConfirmedUtc datetime2(3) NOT NULL,
    DataSourceId varchar(10) NULL,
    IngestionJobId varchar(10) NULL,
    LastSuccessfulSyncUtc datetime2(3) NULL,
    CompletedSyncRequestId uniqueidentifier NULL,
    CONSTRAINT PK_KnowledgeSource PRIMARY KEY (AccountId, LibraryId, Id),
    CONSTRAINT FK_KnowledgeSource_Library FOREIGN KEY (AccountId, LibraryId)
        REFERENCES dbo.KnowledgeLibrary(AccountId, Id) ON DELETE CASCADE,
    CONSTRAINT CK_KnowledgeSource_Kind CHECK (Kind = 'Website'),
    CONSTRAINT CK_KnowledgeSource_CrawlDepth CHECK (CrawlDepth BETWEEN 0 AND 1)
);
CREATE UNIQUE INDEX UX_KnowledgeSource_AwsId
    ON dbo.KnowledgeSource(AccountId, LibraryId, DataSourceId) WHERE DataSourceId IS NOT NULL;

INSERT dbo.KnowledgeSource (
    AccountId, LibraryId, Id, Kind, SeedUrl, CrawlDepth, PermissionConfirmedUtc,
    DataSourceId, IngestionJobId, LastSuccessfulSyncUtc, CompletedSyncRequestId
)
SELECT AccountId, Id, Id, 'Website', SeedUrl, CrawlDepth, PermissionConfirmedUtc,
    DataSourceId, IngestionJobId, LastSuccessfulSyncUtc, CASE WHEN State = 'Ready' THEN SyncRequestId END
FROM dbo.KnowledgeLibrary;

ALTER TABLE dbo.KnowledgeLibrary DROP CONSTRAINT CK_KnowledgeLibrary_CrawlDepth;
ALTER TABLE dbo.KnowledgeLibrary DROP COLUMN SeedUrl, CrawlDepth, PermissionConfirmedUtc, DataSourceId, IngestionJobId;
ALTER TABLE dbo.KnowledgeLibrary ADD SourceSetVersion int NOT NULL
    CONSTRAINT DF_KnowledgeLibrary_SourceSetVersion DEFAULT 0;
ALTER TABLE dbo.AgentKnowledgeLibrary ADD VisitorSourceSetVersion int NOT NULL
    CONSTRAINT DF_AgentKnowledgeLibrary_VisitorSourceSetVersion DEFAULT 0;
