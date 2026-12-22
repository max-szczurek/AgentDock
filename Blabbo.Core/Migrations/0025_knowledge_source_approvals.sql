ALTER TABLE dbo.KnowledgeSource ADD
    VisitorEligible bit NOT NULL CONSTRAINT DF_KnowledgeSource_VisitorEligible DEFAULT 0,
    LastSyncAttemptUtc datetime2(3) NULL,
    SyncFailure nvarchar(200) NULL;

ALTER TABLE dbo.KnowledgeLibrary ADD SyncSourceId uniqueidentifier NULL;
ALTER TABLE dbo.AgentKnowledgeLibrary ADD VisitorSourcesJson nvarchar(256) NULL;
GO

-- A library-wide grant cannot identify any explicitly approved source.
UPDATE dbo.AgentKnowledgeLibrary SET VisitorGrantId = NULL WHERE VisitorGrantId IS NOT NULL;
ALTER TABLE dbo.AgentKnowledgeLibrary ADD CONSTRAINT CK_AgentKnowledgeLibrary_VisitorSources CHECK (
    (VisitorGrantId IS NULL AND VisitorSourcesJson IS NULL)
    OR (VisitorGrantId IS NOT NULL AND VisitorSourcesJson IS NOT NULL AND ISJSON(VisitorSourcesJson) = 1)
);
