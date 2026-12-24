-- Searches must not change the rowversion that protects a library's upload and ingestion operations.
CREATE TABLE dbo.KnowledgeLibraryUsage (
    AccountId uniqueidentifier NOT NULL,
    LibraryId uniqueidentifier NOT NULL,
    DayUtc date NOT NULL,
    Requests int NOT NULL CONSTRAINT CK_KnowledgeLibraryUsage_Requests CHECK (Requests >= 0),
    CONSTRAINT PK_KnowledgeLibraryUsage PRIMARY KEY (AccountId, LibraryId),
    CONSTRAINT FK_KnowledgeLibraryUsage_Library FOREIGN KEY (AccountId, LibraryId)
        REFERENCES dbo.KnowledgeLibrary(AccountId, Id) ON DELETE CASCADE
);

INSERT dbo.KnowledgeLibraryUsage (AccountId, LibraryId, DayUtc, Requests)
SELECT AccountId, Id, UsageDayUtc, RetrievalCount
FROM dbo.KnowledgeLibrary WHERE RetrievalCount > 0;
