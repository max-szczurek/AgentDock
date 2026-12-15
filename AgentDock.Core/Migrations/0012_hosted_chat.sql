CREATE UNIQUE INDEX UX_VisitorSession_HostedIdentity
    ON dbo.VisitorSession (AgentId, ExternalUserId)
    WHERE Mode = N'Signed' AND ExternalUserId IS NOT NULL;
