CREATE TABLE dbo.ChatAttachment (
    Id uniqueidentifier NOT NULL CONSTRAINT PK_ChatAttachment PRIMARY KEY,
    ConversationId uniqueidentifier NOT NULL CONSTRAINT FK_ChatAttachment_Conversation
        REFERENCES dbo.Conversation(Id) ON DELETE CASCADE,
    TurnId uniqueidentifier NULL,
    Name nvarchar(255) NOT NULL,
    Kind varchar(8) NOT NULL,
    Size bigint NOT NULL CONSTRAINT CK_ChatAttachment_Size CHECK (Size BETWEEN 1 AND 10485760),
    ExpiresUtc datetime2 NOT NULL,
    Deleted bit NOT NULL,
    Purged bit NOT NULL
);
CREATE INDEX IX_ChatAttachment_Conversation ON dbo.ChatAttachment(ConversationId,Id);
CREATE INDEX IX_ChatAttachment_Expiry ON dbo.ChatAttachment(Purged,ExpiresUtc);
