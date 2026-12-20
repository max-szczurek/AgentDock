ALTER TABLE dbo.HostedIntegration ADD PageContextEnabled bit NOT NULL
    CONSTRAINT DF_HostedIntegration_PageContextEnabled DEFAULT 0;
