-- Uruchomic w bazie LexEna (LexEnaMeritumEntities), po etapie 005.
-- Zapis niezmiennego zestawu danych raportu Telerik: podglad i eksport Excel
-- korzystaja z tego samego wyniku. Skrypt nie zmienia spraw ani danych Wieny.
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'dbo.BillingImportBatch', N'U') IS NULL
BEGIN
    RAISERROR(N'Brak tabeli paczek importu w bazie LexEna. Sprawdz wybrana baze i wykonaj poprzednie etapy.', 16, 1);
    RETURN;
END;

BEGIN TRANSACTION;

IF OBJECT_ID(N'dbo.BillingDistributionReportSnapshot', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.BillingDistributionReportSnapshot
    (
        ReportId uniqueidentifier NOT NULL,
        BatchId uniqueidentifier NOT NULL,
        Firma int NOT NULL,
        GeneratedAt datetime NOT NULL,
        GeneratedBy nvarchar(256) NOT NULL,
        ReportXml nvarchar(max) NOT NULL,
        CONSTRAINT PK_BillingDistributionReportSnapshot PRIMARY KEY (ReportId),
        CONSTRAINT FK_BillingDistributionReportSnapshot_Batch FOREIGN KEY (BatchId)
            REFERENCES dbo.BillingImportBatch (Id)
    );
END;

IF NOT EXISTS
(
    SELECT 1 FROM sys.indexes
    WHERE object_id = OBJECT_ID(N'dbo.BillingDistributionReportSnapshot')
      AND name = N'IX_BillingDistributionReportSnapshot_Batch'
)
    CREATE NONCLUSTERED INDEX IX_BillingDistributionReportSnapshot_Batch
        ON dbo.BillingDistributionReportSnapshot (BatchId, GeneratedAt);

COMMIT TRANSACTION;
GO
