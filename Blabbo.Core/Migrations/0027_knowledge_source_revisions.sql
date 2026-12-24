ALTER TABLE dbo.KnowledgeSource ADD ApprovalVersion int NOT NULL
    CONSTRAINT DF_KnowledgeSource_ApprovalVersion DEFAULT 0;
ALTER TABLE dbo.KnowledgeLibrary ADD ReplacementSourceId uniqueidentifier NULL;
ALTER TABLE dbo.AgentKnowledgeLibrary ADD VisitorSourceGrantsJson nvarchar(2048) NULL
    CONSTRAINT CK_AgentKnowledgeLibrary_VisitorSourceGrants CHECK (ISJSON(VisitorSourceGrantsJson) = 1);
GO

-- Only currently valid library grants can be converted to source-version grants.
UPDATE assignment SET VisitorSourceGrantsJson = NULLIF(grants.GrantsJson, N'[]')
FROM dbo.AgentKnowledgeLibrary AS assignment
JOIN dbo.KnowledgeLibrary AS library
    ON library.AccountId = assignment.AccountId AND library.Id = assignment.LibraryId
CROSS APPLY (
    SELECT source.Id AS SourceId, source.ApprovalVersion AS SourceVersion, NEWID() AS GrantId, source.DocumentKey
    FROM dbo.KnowledgeSource AS source
    WHERE source.AccountId = assignment.AccountId AND source.LibraryId = assignment.LibraryId
        AND source.VisitorEligible = 1 AND source.DataSourceId IS NOT NULL
        AND (source.DocumentState IS NULL OR source.DocumentState = 'Stored')
        AND EXISTS (SELECT 1 FROM OPENJSON(assignment.VisitorSourcesJson) AS approved
                    WHERE approved.[type] = 1 AND DATALENGTH(approved.[value]) = 72
                        AND TRY_CONVERT(uniqueidentifier, approved.[value]) = source.Id)
    ORDER BY source.Id
    FOR JSON PATH
) AS grants(GrantsJson)
WHERE assignment.VisitorGrantId IS NOT NULL AND assignment.VisitorSourceSetVersion = library.SourceSetVersion;
