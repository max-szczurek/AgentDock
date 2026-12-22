ALTER TABLE dbo.KnowledgeSource ADD
    PublicDocumentUrl nvarchar(1024) NULL,
    IsPastedText bit NOT NULL CONSTRAINT DF_KnowledgeSource_IsPastedText DEFAULT 0,
    CrawlHost bit NOT NULL CONSTRAINT DF_KnowledgeSource_CrawlHost DEFAULT 0;
GO

ALTER TABLE dbo.KnowledgeSource DROP CONSTRAINT CK_KnowledgeSource_CrawlDepth;
ALTER TABLE dbo.KnowledgeSource ADD CONSTRAINT CK_KnowledgeSource_CrawlDepth CHECK (
    CrawlDepth BETWEEN 0 AND 2 AND (CrawlHost = 0 OR (Kind = 'Website' AND CrawlDepth > 0))
);
ALTER TABLE dbo.KnowledgeSource ADD CONSTRAINT CK_KnowledgeSource_Import CHECK (
    (PublicDocumentUrl IS NULL AND IsPastedText = 0)
    OR (Kind = 'Document' AND (PublicDocumentUrl IS NULL OR IsPastedText = 0))
);
