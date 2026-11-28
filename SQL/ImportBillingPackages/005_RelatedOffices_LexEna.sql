-- Uruchomic w bazie LexEna (LexEnaMeritumEntities), po etapie 003.
-- Kancelarie powiazane sluza wylacznie rozpoznawaniu historii dluznika.
-- Skrypt nie zmienia konfiguracji istniejacych jednostek ani spraw w Wienie.
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'dbo.JednostkaWindykacji', N'U') IS NULL
   OR COL_LENGTH(N'dbo.JednostkaWindykacji', N'WienaFirmaId') IS NULL
   OR COL_LENGTH(N'dbo.JednostkaWindykacji', N'SymbolSprawWiena') IS NULL
BEGIN
    RAISERROR(N'Brak konfiguracji kancelarii z poprzednich etapow. Sprawdz baze i wykonaj etapy 002 oraz 003.', 16, 1);
    RETURN;
END;

BEGIN TRANSACTION;

IF OBJECT_ID(N'dbo.JednostkaWindykacjiPowiazana', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.JednostkaWindykacjiPowiazana
    (
        WienaFirmaId int NOT NULL,
        JednostkaWindykacjiId int NOT NULL,
        -- Jedna kancelaria powiazana moze miec tylko jedna jednostke nadrzedna.
        CONSTRAINT PK_JednostkaWindykacjiPowiazana PRIMARY KEY (WienaFirmaId),
        CONSTRAINT CK_JednostkaWindykacjiPowiazana_PositiveIds CHECK (WienaFirmaId > 0 AND JednostkaWindykacjiId > 0),
        CONSTRAINT FK_JednostkaWindykacjiPowiazana_Jednostka FOREIGN KEY (JednostkaWindykacjiId)
            REFERENCES dbo.JednostkaWindykacji (Id) ON DELETE CASCADE
    );
END;

IF NOT EXISTS
(
    SELECT 1 FROM sys.indexes
    WHERE object_id = OBJECT_ID(N'dbo.JednostkaWindykacjiPowiazana')
      AND name = N'IX_JednostkaWindykacjiPowiazana_Jednostka'
)
    CREATE NONCLUSTERED INDEX IX_JednostkaWindykacjiPowiazana_Jednostka
        ON dbo.JednostkaWindykacjiPowiazana (JednostkaWindykacjiId);

-- Ochrona dziala rowniez przy rownoleglym zapisie i zmianie kancelarii glownej.
-- Dopuszczalne jest, aby kancelaria powiazana byla kancelaria glowna INNEJ
-- jednostki. Nie jest to powiazanie przechodnie; dotyczy tylko wskazanego rodzica.
IF OBJECT_ID(N'dbo.TR_JednostkaWindykacjiPowiazana_Validate', N'TR') IS NULL
    EXEC(N'CREATE TRIGGER dbo.TR_JednostkaWindykacjiPowiazana_Validate
        ON dbo.JednostkaWindykacjiPowiazana AFTER INSERT, UPDATE AS RETURN;');

EXEC(N'ALTER TRIGGER dbo.TR_JednostkaWindykacjiPowiazana_Validate
ON dbo.JednostkaWindykacjiPowiazana AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS
    (
        SELECT 1 FROM inserted AS r
        INNER JOIN dbo.JednostkaWindykacji AS u WITH (UPDLOCK, HOLDLOCK)
            ON u.Id = r.JednostkaWindykacjiId
        WHERE u.WienaFirmaId = r.WienaFirmaId OR u.WienaFirmaId IS NULL
            OR u.WienaFirmaId <= 0 OR ISNULL(u.TypJednostki, 0) <> 1
    )
    BEGIN
        RAISERROR(N''Kancelaria powiazana musi nalezec do zewnetrznej jednostki z inna kancelaria glowna w Wienie.'', 16, 1);
        ROLLBACK TRANSACTION;
        RETURN;
    END;
END;');

IF OBJECT_ID(N'dbo.TR_JednostkaWindykacji_RelatedOffices', N'TR') IS NULL
    EXEC(N'CREATE TRIGGER dbo.TR_JednostkaWindykacji_RelatedOffices
        ON dbo.JednostkaWindykacji AFTER UPDATE AS RETURN;');

EXEC(N'ALTER TRIGGER dbo.TR_JednostkaWindykacji_RelatedOffices
ON dbo.JednostkaWindykacji AFTER UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF NOT (UPDATE(WienaFirmaId) OR UPDATE(TypJednostki)) RETURN;
    IF EXISTS
    (
        SELECT 1 FROM inserted AS u
        INNER JOIN dbo.JednostkaWindykacjiPowiazana AS r WITH (UPDLOCK, HOLDLOCK)
            ON r.JednostkaWindykacjiId = u.Id
        WHERE u.WienaFirmaId = r.WienaFirmaId OR u.WienaFirmaId IS NULL
            OR u.WienaFirmaId <= 0 OR ISNULL(u.TypJednostki, 0) <> 1
    )
    BEGIN
        RAISERROR(N''Najpierw usun kolidujace kancelarie powiazane. Jednostka nadrzedna musi pozostac zewnetrzna kancelaria z innym mapowaniem Wieny.'', 16, 1);
        ROLLBACK TRANSACTION;
        RETURN;
    END;
END;');

COMMIT TRANSACTION;
GO
