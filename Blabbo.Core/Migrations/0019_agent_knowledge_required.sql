ALTER TABLE dbo.Agent ADD KnowledgeRequired bit NOT NULL CONSTRAINT DF_Agent_KnowledgeRequired DEFAULT 0;
ALTER TABLE dbo.ConversationMessage ADD KnowledgePreview bit NOT NULL CONSTRAINT DF_CM_KnowledgePreview DEFAULT 0;
