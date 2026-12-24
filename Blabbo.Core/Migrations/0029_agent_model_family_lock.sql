ALTER TABLE dbo.Agent ADD LockModelFamily bit NOT NULL CONSTRAINT DF_Agent_LockModelFamily DEFAULT 0;
