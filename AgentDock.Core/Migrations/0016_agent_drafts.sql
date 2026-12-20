ALTER TABLE dbo.Agent ADD DraftOfId uniqueidentifier NULL,
    HasPublished bit NOT NULL CONSTRAINT DF_Agent_HasPublished DEFAULT 1;
ALTER TABLE dbo.Account ADD PreferAgentList bit NOT NULL CONSTRAINT DF_Account_PreferAgentList DEFAULT 0;
GO
ALTER TABLE dbo.Agent ADD CONSTRAINT FK_Agent_DraftOf
    FOREIGN KEY (AccountId, DraftOfId) REFERENCES dbo.Agent(AccountId, Id);
ALTER TABLE dbo.Agent ADD CONSTRAINT CK_Agent_DraftDisabled
    CHECK (Status = 'Disabled' OR (DraftOfId IS NULL AND HasPublished = 1));
CREATE UNIQUE INDEX UX_Agent_ActiveDraft ON dbo.Agent(DraftOfId)
    WHERE DraftOfId IS NOT NULL AND DeletedUtc IS NULL;
GO
