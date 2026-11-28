-- Uruchomic w bazie LexEna (LexEnaMeritumEntities), po poprzednich etapach.
-- Jedna domyslna kancelaria Wieny dla EZRM na firme aplikacji.
-- Brak ustawienia zachowuje dotychczasowy sposob wykluczania bez kancelarii.
-- Skrypt nie zmienia spraw ani konfiguracji w Wienie i nie uzupelnia starych EZRM.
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

IF OBJECT_ID(N'dbo.BillingExclusionConfiguration', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.BillingExclusionConfiguration
    (
        Firma int NOT NULL,
        WienaFirmaId int NULL,
        CONSTRAINT PK_BillingExclusionConfiguration PRIMARY KEY (Firma),
        CONSTRAINT CK_BillingExclusionConfiguration_Firma CHECK (Firma > 0),
        CONSTRAINT CK_BillingExclusionConfiguration_Office CHECK (WienaFirmaId IS NULL OR WienaFirmaId > 0)
    );
END;

COMMIT TRANSACTION;
GO
