CREATE TABLE dbo.KnowledgeLibrary (
    AccountId uniqueidentifier NOT NULL,
    Id uniqueidentifier NOT NULL,
    Name nvarchar(140) NOT NULL,
    SeedUrl nvarchar(1024) NOT NULL,
    CrawlDepth int NOT NULL,
    PermissionConfirmedUtc datetime2(3) NOT NULL,
    State varchar(16) NOT NULL,
    KnowledgeBaseId varchar(10) NULL,
    DataSourceId varchar(10) NULL,
    IngestionJobId varchar(10) NULL,
    SyncRequestId uniqueidentifier NULL,
    LastSyncAttemptUtc datetime2(3) NULL,
    LastSuccessfulSyncUtc datetime2(3) NULL,
    Failure nvarchar(200) NULL,
    LeaseUntilUtc datetime2(3) NULL,
    UsageDayUtc date NOT NULL,
    RetrievalCount int NOT NULL,
    Version rowversion NOT NULL,
    CONSTRAINT PK_KnowledgeLibrary PRIMARY KEY (AccountId, Id),
    CONSTRAINT FK_KnowledgeLibrary_Account FOREIGN KEY (AccountId) REFERENCES dbo.Account(Id),
    CONSTRAINT CK_KnowledgeLibrary_State CHECK (State IN ('New','Syncing','Ready','Failed','Deleting')),
    CONSTRAINT CK_KnowledgeLibrary_CrawlDepth CHECK (CrawlDepth BETWEEN 0 AND 1)
);
CREATE UNIQUE INDEX UX_KnowledgeLibrary_AwsId ON dbo.KnowledgeLibrary(KnowledgeBaseId)
    WHERE KnowledgeBaseId IS NOT NULL;

CREATE TABLE dbo.AgentKnowledgeLibrary (
    AccountId uniqueidentifier NOT NULL,
    AgentId uniqueidentifier NOT NULL,
    LibraryId uniqueidentifier NOT NULL,
    CONSTRAINT PK_AgentKnowledgeLibrary PRIMARY KEY (AccountId, AgentId, LibraryId),
    CONSTRAINT FK_AgentKnowledgeLibrary_Agent FOREIGN KEY (AccountId, AgentId) REFERENCES dbo.Agent(AccountId, Id),
    CONSTRAINT FK_AgentKnowledgeLibrary_Library FOREIGN KEY (AccountId, LibraryId)
        REFERENCES dbo.KnowledgeLibrary(AccountId, Id) ON DELETE CASCADE
);
CREATE INDEX IX_AgentKnowledgeLibrary_Library ON dbo.AgentKnowledgeLibrary(AccountId, LibraryId);
