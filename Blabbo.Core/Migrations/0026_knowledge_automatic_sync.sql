ALTER TABLE dbo.KnowledgeSource ADD SyncQueued bit NOT NULL
    CONSTRAINT DF_KnowledgeSource_SyncQueued DEFAULT 0;

ALTER TABLE dbo.KnowledgeLibrary ADD NextSyncCheckUtc datetime2(3) NULL;
