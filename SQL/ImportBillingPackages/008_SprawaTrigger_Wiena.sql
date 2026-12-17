-- WIENA. Przed wdrozeniem zbiorczego EZRM. Zachowac obecna definicje jako
-- skrypt ALTER i porownac logike obu wersji na kopii testowej bazy.
-- Zmienia wyzwalacz dla wszystkich klientow Wieny. Nie uzupelnia historii.
-- Uruchomic caly skrypt w wybranej bazie. Bez USE, DROP ani CREATE.
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

DECLARE @triggerId int;
SET @triggerId = OBJECT_ID(N'dbo.sprawa_iu_tr', N'TR');

IF OBJECT_ID(N'dbo.sprawa', N'U') IS NULL
   OR OBJECT_ID(N'dbo.log_table', N'U') IS NULL
   OR OBJECT_ID(N'dbo.log_spr_kance', N'U') IS NULL
   OR NOT EXISTS
   (
       SELECT 1 FROM sys.triggers AS t
       JOIN sys.trigger_events AS e ON e.object_id = t.object_id
       WHERE t.object_id = @triggerId AND t.parent_id = OBJECT_ID(N'dbo.sprawa')
         AND t.is_instead_of_trigger = 0 AND e.type_desc = N'UPDATE'
   )
BEGIN
    RAISERROR(N'Brak tabel Wieny lub wyzwalacza dbo.sprawa_iu_tr AFTER UPDATE na dbo.sprawa. Sprawdz wybrana baze.', 16, 1);
    RETURN;
END;

-- ALTER wlacza wylaczony wyzwalacz i kasuje FIRST/LAST. Nie zmieniamy
-- automatycznie kolejnosci, innych zdarzen, replikacji ani kontekstu wykonania.
IF EXISTS (SELECT 1 FROM sys.triggers WHERE object_id = @triggerId
           AND (is_disabled = 1 OR is_not_for_replication = 1))
   OR EXISTS (SELECT 1 FROM sys.trigger_events WHERE object_id = @triggerId AND type_desc <> N'UPDATE')
   OR OBJECTPROPERTY(@triggerId, 'ExecIsFirstUpdateTrigger') = 1
   OR OBJECTPROPERTY(@triggerId, 'ExecIsLastUpdateTrigger') = 1
   OR OBJECT_DEFINITION(@triggerId) IS NULL
   OR EXISTS (SELECT 1 FROM sys.sql_modules WHERE object_id = @triggerId AND execute_as_principal_id IS NOT NULL)
BEGIN
    RAISERROR(N'Niestandardowa konfiguracja dbo.sprawa_iu_tr. Porownaj definicje i ustawienia przed zmiana.', 16, 1);
    RETURN;
END;

-- RETURN nie zatrzymalby w SSMS osobnego ALTER po GO. Dlatego sprawdzenia
-- i wywolanie ALTER sa w tej samej partii skryptu.
EXEC sys.sp_executesql N'ALTER TRIGGER [dbo].[sprawa_iu_tr] ON [dbo].[sprawa]
AFTER UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF NOT EXISTS (SELECT 1 FROM inserted) RETURN;

    DECLARE @teraz datetime, @sid int;
    SET @teraz = GETDATE();
    SET @sid = (SUSER_SID() / 65536) & 65535;

    -- Ochrona przed rekurencja przy RECURSIVE_TRIGGERS ON.
    IF TRIGGER_NESTLEVEL(@@PROCID, ''AFTER'', ''DML'') = 1
    BEGIN
        UPDATE s SET d_modyfikacji = @teraz, modyfikator = @sid
        FROM dbo.sprawa AS s
        JOIN inserted AS i ON i.ident = s.ident;
    END;

    IF UPDATE(arch_paczka) OR UPDATE(arch_teczka)
    BEGIN
        -- W modelu Wieny arch_paczka i arch_teczka to varchar(30).
        INSERT dbo.log_table
            (d_usniecia, kto_usun, kto_usun_domena, tabela, ident_wiersza, id_sprawy, opis, opr_sid)
        SELECT @teraz, SUSER_NAME(), SUSER_SNAME(), ''sprawa'', i.ident, i.ident,
               ''Zmiana: paczki '' + a.paczka_przed + '' na '' + a.paczka_po
               + '' teczki z '' + a.teczka_przed + '' na '' + a.teczka_po, @sid
        FROM inserted AS i
        JOIN deleted AS d ON d.ident = i.ident
        CROSS APPLY
        (
            SELECT ISNULL(NULLIF(CONVERT(varchar(30), d.arch_paczka), ''''), ''0'') AS paczka_przed,
                   ISNULL(NULLIF(CONVERT(varchar(30), i.arch_paczka), ''''), ''0'') AS paczka_po,
                   ISNULL(NULLIF(CONVERT(varchar(30), d.arch_teczka), ''''), ''0'') AS teczka_przed,
                   ISNULL(NULLIF(CONVERT(varchar(30), i.arch_teczka), ''''), ''0'') AS teczka_po
        ) AS a
        WHERE a.paczka_przed <> a.paczka_po OR a.teczka_przed <> a.teczka_po;
    END;

    IF UPDATE(sygnatura)
    BEGIN
        INSERT dbo.log_table
            (d_usniecia, kto_usun, kto_usun_domena, tabela, ident_wiersza, id_sprawy, opis, opr_sid)
        SELECT @teraz, SUSER_NAME(), SUSER_SNAME(), ''sprawa'', i.ident, i.ident,
               ''Zmiana: sygnatury '' + ISNULL(d.sygnatura, ''<NULL>'') + '' na '' + ISNULL(i.sygnatura, ''<NULL>''), @sid
        FROM inserted AS i
        JOIN deleted AS d ON d.ident = i.ident
        WHERE d.sygnatura <> i.sygnatura
           OR (d.sygnatura IS NULL AND i.sygnatura IS NOT NULL)
           OR (d.sygnatura IS NOT NULL AND i.sygnatura IS NULL);
    END;

    IF UPDATE(id_kancelarii)
    BEGIN
        DECLARE @zmiany TABLE
        (
            id_sprawy int PRIMARY KEY,
            id_kancelarii int NOT NULL,
            d_przypisania datetime NOT NULL
        );
        INSERT @zmiany (id_sprawy, id_kancelarii, d_przypisania)
        SELECT i.ident, ISNULL(i.id_kancelarii, 0), ISNULL(i.data_lexena, @teraz)
        FROM inserted AS i
        JOIN deleted AS d ON d.ident = i.ident
        WHERE ISNULL(d.id_kancelarii, 0) <> ISNULL(i.id_kancelarii, 0);

        IF EXISTS (SELECT 1 FROM @zmiany)
        BEGIN
            UPDATE k SET aktualna = 0
            FROM dbo.log_spr_kance AS k
            JOIN @zmiany AS z ON z.id_sprawy = k.id_sprawy
            WHERE k.aktualna <> 0 OR k.aktualna IS NULL;

            INSERT dbo.log_spr_kance
                (id_sprawy, id_kancelarii, d_przypisania, sposob, aktualna, kreator_sid, d_kreacji)
            SELECT z.id_sprawy, z.id_kancelarii, z.d_przypisania, ''U'', 1, @sid, @teraz
            FROM @zmiany AS z;
        END;
    END;
END;';
GO
