CREATE TABLE dbo.HostedIntegration (
    Id uniqueidentifier NOT NULL CONSTRAINT PK_HostedIntegration PRIMARY KEY,
    AccountId uniqueidentifier NOT NULL,
    AgentId uniqueidentifier NOT NULL,
    ConnectionId uniqueidentifier NULL,
    Name nvarchar(100) NOT NULL,
    HistoryMode nvarchar(10) NOT NULL,
    CredentialMode nvarchar(10) NOT NULL,
    WorkspaceArgument nvarchar(128) NULL,
    AllowedToolsJson nvarchar(max) NOT NULL,
    Enabled bit NOT NULL,
    CreatedUtc datetime2(3) NOT NULL,
    UpdatedUtc datetime2(3) NOT NULL,
    CONSTRAINT UQ_HostedIntegration_Scope UNIQUE (AccountId, AgentId, Id),
    CONSTRAINT FK_HostedIntegration_Agent FOREIGN KEY (AccountId, AgentId)
        REFERENCES dbo.Agent(AccountId, Id) ON DELETE CASCADE,
    CONSTRAINT FK_HostedIntegration_Connection FOREIGN KEY (AccountId, ConnectionId)
        REFERENCES dbo.[Connection](AccountId, Id),
    CONSTRAINT CK_HostedIntegration_History CHECK (HistoryMode IN ('Host', 'AgentDock')),
    CONSTRAINT CK_HostedIntegration_Credential CHECK (CredentialMode IN ('Stored', 'PerTurn')),
    CONSTRAINT CK_HostedIntegration_Tools CHECK (ISJSON(AllowedToolsJson) = 1)
);
GO
CREATE INDEX IX_HostedIntegration_Account ON dbo.HostedIntegration(AccountId, Name);
GO
CREATE TABLE dbo.HostedIntegrationKey (
    Id uniqueidentifier NOT NULL CONSTRAINT PK_HostedIntegrationKey PRIMARY KEY,
    IntegrationId uniqueidentifier NOT NULL,
    Name nvarchar(100) NOT NULL,
    KeyHash binary(32) NOT NULL,
    CreatedUtc datetime2(3) NOT NULL,
    RevokedUtc datetime2(3) NULL,
    CONSTRAINT FK_HostedIntegrationKey_Integration FOREIGN KEY (IntegrationId)
        REFERENCES dbo.HostedIntegration(Id) ON DELETE CASCADE
);
GO
CREATE INDEX IX_HostedIntegrationKey_Integration ON dbo.HostedIntegrationKey(IntegrationId);
GO
ALTER TABLE dbo.VisitorSession ADD HostedIntegrationId uniqueidentifier NULL;
ALTER TABLE dbo.Conversation ADD HostedIntegrationId uniqueidentifier NULL;
GO
ALTER TABLE dbo.VisitorSession ADD CONSTRAINT FK_VisitorSession_HostedIntegration
    FOREIGN KEY (AccountId, AgentId, HostedIntegrationId) REFERENCES dbo.HostedIntegration(AccountId, AgentId, Id);
ALTER TABLE dbo.Conversation ADD CONSTRAINT FK_Conversation_HostedIntegration
    FOREIGN KEY (AccountId, AgentId, HostedIntegrationId) REFERENCES dbo.HostedIntegration(AccountId, AgentId, Id);
GO
DROP INDEX UX_VisitorSession_HostedIdentity ON dbo.VisitorSession;
CREATE UNIQUE INDEX UX_VisitorSession_HostedIdentity
    ON dbo.VisitorSession (AgentId, ExternalUserId)
    WHERE Mode = N'Signed' AND ExternalUserId IS NOT NULL AND HostedIntegrationId IS NULL;
CREATE UNIQUE INDEX UX_VisitorSession_IntegrationIdentity
    ON dbo.VisitorSession (HostedIntegrationId, ExternalUserId, ExternalSessionId)
    WHERE HostedIntegrationId IS NOT NULL;
