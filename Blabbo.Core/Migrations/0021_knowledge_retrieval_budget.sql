CREATE TABLE dbo.KnowledgeRetrievalDaily (
    DayUtc date NOT NULL CONSTRAINT PK_KnowledgeRetrievalDaily PRIMARY KEY,
    Requests int NOT NULL CONSTRAINT CK_KnowledgeRetrievalDaily_Requests CHECK (Requests >= 0)
);
