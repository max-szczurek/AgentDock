ALTER TABLE dbo.ManagementEvent ADD
    RequestId uniqueidentifier NULL,
    RequestHash binary(32) NULL,
    ResultTag varchar(100) NULL;
GO
CREATE UNIQUE INDEX UX_ManagementEvent_Request
    ON dbo.ManagementEvent(AccountId, ActorId, RequestId) WHERE RequestId IS NOT NULL;
