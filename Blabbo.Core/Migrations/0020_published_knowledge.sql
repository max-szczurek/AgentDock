ALTER TABLE dbo.AgentKnowledgeLibrary ADD VisitorGrantId uniqueidentifier NULL;
ALTER TABLE dbo.Agent ADD KnowledgeEverPublished bit NOT NULL CONSTRAINT DF_Agent_KnowledgeEverPublished DEFAULT 0;
ALTER TABLE dbo.ConversationMessage ADD KnowledgeReadsJson nvarchar(max) NULL;
