IF EXISTS (
    SELECT NormalizedEmail FROM dbo.AspNetUsers WHERE NormalizedEmail IS NOT NULL
    GROUP BY NormalizedEmail HAVING COUNT(*) > 1
)
    THROW 51017, 'Resolve duplicate normalized user emails before enabling email sign-in.', 1;
GO

DROP INDEX EmailIndex ON dbo.AspNetUsers;
CREATE UNIQUE INDEX EmailIndex ON dbo.AspNetUsers (NormalizedEmail) WHERE NormalizedEmail IS NOT NULL;
GO

CREATE TABLE dbo.AccountLink (
    Purpose nvarchar(32) NOT NULL,
    NormalizedEmail nvarchar(256) NOT NULL,
    Email nvarchar(256) NOT NULL,
    TokenDigest char(64) NOT NULL,
    Binding nvarchar(450) NULL,
    ExpiresAt datetimeoffset NOT NULL,
    CONSTRAINT PK_AccountLink PRIMARY KEY (Purpose, NormalizedEmail)
);
CREATE UNIQUE INDEX IX_AccountLink_TokenDigest ON dbo.AccountLink (TokenDigest);
CREATE INDEX IX_AccountLink_ExpiresAt ON dbo.AccountLink (ExpiresAt);
