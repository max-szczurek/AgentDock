CREATE TABLE dbo.ManagementKey (
    Id uniqueidentifier NOT NULL PRIMARY KEY,
    AccountId uniqueidentifier NOT NULL REFERENCES dbo.Account(Id) ON DELETE CASCADE,
    OwnerUserId nvarchar(450) NOT NULL,
    Label nvarchar(80) NOT NULL,
    Digest binary(32) NOT NULL,
    Suffix char(6) NOT NULL,
    CreatedUtc datetime2 NOT NULL,
    ExpiresUtc datetime2 NULL,
    LastUsedUtc datetime2 NULL,
    RevokedUtc datetime2 NULL
);
CREATE INDEX IX_ManagementKey_Account ON dbo.ManagementKey(AccountId, CreatedUtc DESC);

CREATE TABLE dbo.ManagementEvent (
    Id uniqueidentifier NOT NULL PRIMARY KEY,
    AccountId uniqueidentifier NOT NULL REFERENCES dbo.Account(Id) ON DELETE CASCADE,
    ActorId nvarchar(450) NOT NULL,
    Operation nvarchar(64) NOT NULL,
    ResourceId uniqueidentifier NOT NULL,
    CreatedUtc datetime2 NOT NULL
);
CREATE INDEX IX_ManagementEvent_Account ON dbo.ManagementEvent(AccountId, CreatedUtc DESC);
