-- Uruchomić w bazie WIENA podczas oczekiwania na „Wyklucz z podziału”.
-- Powtórzyć po kilku sekundach. Skrypt nie odczytuje treści spraw ani poleceń SQL.
-- Porównać wyniki z godziną kliknięcia i liczbą nowych wykluczeń.
-- Brak blokad po zakończeniu operacji nie wyklucza wcześniejszego oczekiwania.
DECLARE @Sprawa int;
SET @Sprawa = OBJECT_ID(N'dbo.sprawa', N'U');
IF @Sprawa IS NULL
BEGIN
    SELECT N'Nie znaleziono dbo.sprawa. Sprawdź bazę Wiena i uprawnienia do jej metadanych.' AS Informacja;
    RETURN;
END;

-- 1. Stan bieżący. WAIT lub CONVERT wraz z LCK_M_* oznacza czekanie na blokadę.
-- GRANT / OBJECT / X oznacza blokadę wyłączną całej tabeli. Jej właściciel
-- może sam czekać na inną sesję. Sprawdzić również SPID blokujący oraz jego stan.
-- Sesja sleeping z otwartą transakcją może nadal blokować zapisy.
-- Wiersze są pogrupowane według sesji, rodzaju, trybu i stanu blokady.
-- Liczba blokad nie jest liczbą spraw. SPID sam nie identyfikuje operacji EZRM.
DECLARE @DostepDMV bit;
SET @DostepDMV = CASE WHEN HAS_PERMS_BY_NAME(NULL, NULL, N'VIEW SERVER STATE') = 1
                        OR HAS_PERMS_BY_NAME(NULL, NULL, N'VIEW SERVER PERFORMANCE STATE') = 1
                      THEN 1 ELSE 0 END;
IF @DostepDMV = 0
    SELECT N'Brak dostępu do blokad innych sesji. DBA powinien wykonać skrypt z VIEW SERVER STATE lub od SQL Server 2022 VIEW SERVER PERFORMANCE STATE.' AS Informacja;
ELSE
BEGIN
BEGIN TRY
    ;WITH Blokady AS
    (
        SELECT l.request_session_id, l.resource_type, l.request_mode, l.request_status,
               COUNT_BIG(*) AS liczba
        FROM sys.dm_tran_locks AS l
        WHERE l.resource_database_id = DB_ID()
          AND l.request_session_id <> @@SPID
          AND ((l.resource_type = N'OBJECT' AND l.resource_associated_entity_id = @Sprawa)
            OR (l.resource_type IN (N'KEY', N'PAGE', N'RID', N'HOBT')
                AND l.resource_associated_entity_id IN
                    (SELECT p.hobt_id FROM sys.partitions AS p WHERE p.object_id = @Sprawa)))
        GROUP BY l.request_session_id, l.resource_type, l.request_mode, l.request_status
    ),
    Transakcje AS
    (
        SELECT session_id, COUNT_BIG(*) AS liczba
        FROM sys.dm_tran_session_transactions
        GROUP BY session_id
    )
    SELECT GETDATE() AS CzasPomiaru, b.request_session_id AS SPID,
           b.resource_type AS Zasob, b.request_mode AS TrybBlokady,
           b.request_status AS StanBlokady, b.liczba AS LiczbaBlokad,
           s.status AS StanSesji, ISNULL(t.liczba, 0) AS TransakcjeSesji,
           r.command AS Polecenie, r.status AS StanZadania,
           r.total_elapsed_time AS CzasZadaniaMs, r.cpu_time AS CzasCpuMs,
           r.logical_reads AS OdczytyLogiczne, r.wait_type AS TypOczekiwania,
           r.wait_time AS CzasOczekiwaniaMs, NULLIF(r.blocking_session_id, 0) AS BlokujacySPID,
           bs.status AS StanBlokujacego, bt.liczba AS TransakcjeBlokujacego
    FROM Blokady AS b
    LEFT JOIN sys.dm_exec_sessions AS s ON s.session_id = b.request_session_id
    LEFT JOIN Transakcje AS t ON t.session_id = b.request_session_id
    LEFT JOIN sys.dm_exec_requests AS r ON r.session_id = b.request_session_id
    LEFT JOIN sys.dm_exec_sessions AS bs ON bs.session_id = r.blocking_session_id
    LEFT JOIN Transakcje AS bt ON bt.session_id = r.blocking_session_id
    ORDER BY b.request_session_id, b.resource_type, b.request_status, b.request_mode;
END TRY
BEGIN CATCH
    SELECT ERROR_NUMBER() AS NumerBledu,
           N'Nie pobrano blokad. DBA powinien sprawdzić dostęp do DMV (VIEW SERVER STATE lub od SQL Server 2022 VIEW SERVER PERFORMANCE STATE).' AS Informacja;
END CATCH;
END;

-- 2. Wyzwalacze obsługujące UPDATE. Lista i indeksy mogą być niepełne przy
-- ograniczonej widoczności metadanych. Sprawdzić także stan wyzwalacza.
SELECT t.name AS Wyzwalacz, t.is_disabled AS Wylaczony, t.is_instead_of_trigger AS ZamiastUpdate
FROM sys.triggers AS t
JOIN sys.trigger_events AS e ON e.object_id = t.object_id
WHERE t.parent_id = @Sprawa AND e.type_desc = N'UPDATE'
ORDER BY t.name;

-- 3. Statystyki obejmują zakończone wykonania ze wszystkich sesji od umieszczenia
-- planu w pamięci. Porównać przyrost liczby wykonań i łącznego czasu w dwóch
-- pomiarach dla tego samego planu. Brak wyniku nie wyklucza pracy wyzwalacza.
-- Dynamiczny SELECT pozwala pominąć tę część na starszych serwerach bez DMV.
BEGIN TRY
    IF @DostepDMV = 1 AND OBJECT_ID(N'sys.dm_exec_trigger_stats') IS NOT NULL
        EXEC sys.sp_executesql N'
            SELECT GETDATE() AS CzasPomiaru, t.name AS Wyzwalacz,
                   d.cached_time AS PlanOd, d.last_execution_time AS OstatnieWykonanie,
                   d.execution_count AS Wykonania, d.total_elapsed_time / 1000.0 AS CzasRazemMs,
                   d.last_elapsed_time / 1000.0 AS OstatniCzasMs,
                   d.max_elapsed_time / 1000.0 AS MaksymalnyCzasMs
            FROM sys.dm_exec_trigger_stats AS d
            JOIN sys.triggers AS t ON t.object_id = d.object_id
            JOIN sys.trigger_events AS e ON e.object_id = t.object_id
            WHERE d.database_id = DB_ID() AND t.parent_id = @id AND e.type_desc = N''UPDATE''
            ORDER BY t.name, d.cached_time;', N'@id int', @id = @Sprawa;
    ELSE
        SELECT N'Statystyki wyzwalaczy są niedostępne w tej wersji SQL Server lub dla tego konta.' AS Informacja;
END TRY
BEGIN CATCH
    SELECT ERROR_NUMBER() AS NumerBledu,
           N'Nie pobrano statystyk wyzwalaczy. Sprawdź wersję SQL Server i uprawnienia konta do DMV.' AS Informacja;
END CATCH;

-- 4. Odczyt i aktualizacja spraw korzystają z ident. Dla MAX(poz) szukamy
-- indeksu z początkowymi kluczami id_firmy, id_symbol, rok (w dowolnej
-- kolejności) i poz jako kolejnym kluczem. Skuteczność potwierdza plan zapytania.
-- Wyświetlamy wszystkie kolumny pasujących indeksów, aby pokazać kolejność.
SELECT i.name AS Indeks, i.type_desc AS Rodzaj, i.is_disabled AS Wylaczony,
       i.is_unique AS Unikalny, i.has_filter AS Filtrowany,
       ic.key_ordinal AS PozycjaKlucza, ic.is_included_column AS Dolaczona,
       c.name AS Kolumna
FROM sys.indexes AS i
JOIN sys.index_columns AS ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
JOIN sys.columns AS c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
WHERE i.object_id = @Sprawa AND i.is_hypothetical = 0
  AND EXISTS
  (
      SELECT 1
      FROM sys.index_columns AS k
      JOIN sys.columns AS kc ON kc.object_id = k.object_id AND kc.column_id = k.column_id
      WHERE k.object_id = i.object_id AND k.index_id = i.index_id
        AND kc.name IN (N'ident', N'id_firmy', N'id_symbol', N'rok', N'poz')
  )
ORDER BY i.index_id, ic.is_included_column, ic.key_ordinal, ic.index_column_id;

-- 5. Wyzwalacz sprawa_iu_tr wyszukuje przypisania po id_sprawy. Sprawdzić,
-- czy istnieje czynny indeks z tą kolumną jako pierwszym kluczem.
-- Brak indeksu może powodować skanowanie historii przy zmianie kancelarii.
IF OBJECT_ID(N'dbo.log_spr_kance', N'U') IS NOT NULL
BEGIN
    SELECT COUNT(*) AS CzynneIndeksyOdIdSprawy
    FROM sys.indexes AS ix
    JOIN sys.index_columns AS ic ON ic.object_id = ix.object_id AND ic.index_id = ix.index_id
    JOIN sys.columns AS c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
    WHERE ix.object_id = OBJECT_ID(N'dbo.log_spr_kance')
      AND ix.is_disabled = 0 AND ix.is_hypothetical = 0
      AND ic.key_ordinal = 1 AND c.name = N'id_sprawy';
END;

-- 6. Przy zbiorczym zapisie także wyzwalacze na tabelach historii dostają
-- wiele wierszy. Sprawdzić ich obsługę inserted/deleted przed wdrożeniem 008.
SELECT OBJECT_NAME(t.parent_id) AS Tabela, t.name AS Wyzwalacz,
       e.type_desc AS Zdarzenie, t.is_disabled AS Wylaczony
FROM sys.triggers AS t
JOIN sys.trigger_events AS e ON e.object_id = t.object_id
WHERE (t.parent_id = OBJECT_ID(N'dbo.log_table') AND e.type_desc = N'INSERT')
   OR (t.parent_id = OBJECT_ID(N'dbo.log_spr_kance') AND e.type_desc IN (N'INSERT', N'UPDATE'))
ORDER BY Tabela, Wyzwalacz, Zdarzenie;
