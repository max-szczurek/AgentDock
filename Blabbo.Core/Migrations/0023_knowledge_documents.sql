ALTER TABLE dbo.KnowledgeSource DROP CONSTRAINT CK_KnowledgeSource_Kind;

ALTER TABLE dbo.KnowledgeSource ADD
    DocumentName nvarchar(200) NULL,
    DocumentKey varchar(256) NULL,
    PreviousDocumentKey varchar(256) NULL,
    DocumentState varchar(16) NULL;
GO

ALTER TABLE dbo.KnowledgeSource ADD CONSTRAINT CK_KnowledgeSource_Kind CHECK (
    (Kind = 'Website' AND DocumentName IS NULL AND DocumentKey IS NULL
        AND PreviousDocumentKey IS NULL AND DocumentState IS NULL)
    OR (Kind = 'Document' AND SeedUrl = '' AND CrawlDepth = 0 AND DocumentName IS NOT NULL
        AND DocumentKey IS NOT NULL AND DocumentState IS NOT NULL
        AND DocumentState IN ('Uploading', 'Stored', 'Removing'))
);
