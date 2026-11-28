-- Uruchomic w bazie WIENA (wiena_centralEntities), nie w bazie LexEna.
-- Przed wdrozeniem aplikacji. Nie dekretuje zadnych spraw i nie naprawia danych.
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET ARITHABORT ON;
SET NUMERIC_ROUNDABORT OFF;
GO

IF OBJECT_ID(N'dbo.sprawa', N'U') IS NULL
   OR COL_LENGTH(N'dbo.sprawa', N'id_symbol') IS NULL
BEGIN
    RAISERROR(N'Brak tabeli sprawa w bazie Wiena. Sprawdz wybrana baze.', 16, 1);
    RETURN;
END;

BEGIN TRANSACTION;

-- Wiena moze zawierac historyczne duplikaty numeracji. Nie wymagamy ich usuniecia
-- ani unikalnego indeksu na sprawa. Nie tworzymy ani nie usuwamy jej indeksow.
-- LexEna odczytuje MAX(poz) i zapisuje kolejne numery w jednej transakcji,
-- pod blokada TABLOCKX/HOLDLOCK odczytywana przed wyznaczeniem numerow.
-- Uwzglednia tez sprawy usuniete, bez ponownego uzycia ich numerow.

-- Potwierdzenie jest zapisywane w tej samej transakcji co nowe sygnatury.
-- Pozwala odzyskac wynik po utracie odpowiedzi lub awarii zapisu do bazy LexEna.
IF OBJECT_ID(N'dbo.LexEnaBillingDistributionApproval', N'U') IS NULL
    CREATE TABLE dbo.LexEnaBillingDistributionApproval
    (
        BatchId uniqueidentifier NOT NULL,
        Firma int NOT NULL,
        ProposalId uniqueidentifier NOT NULL,
        ApprovedAt datetime NOT NULL,
        ApprovedBy nvarchar(256) NOT NULL,
        ResultXml nvarchar(max) NOT NULL,
        CONSTRAINT PK_LexEnaBillingDistributionApproval PRIMARY KEY (BatchId)
    );

COMMIT TRANSACTION;
GO
