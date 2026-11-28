-- Raport dla bazy Wiena. Jeden wiersz na każdy dzień wyzerowania salda sprawy.
-- Wyzerowanie oznacza przejście łącznego salda kont głównych z wartości
-- niezerowej na koniec poprzedniego dnia do zera na koniec dnia operacji.
DECLARE @DataOd datetime, @DataDo datetime;
SET @DataOd = '20260101';
SET @DataDo = '20260930';

IF OBJECT_ID('tempdb..#WienaZmianyDzienne') IS NOT NULL
    DROP TABLE #WienaZmianyDzienne;

;WITH Ruchy AS
(
    SELECT
        o.id_sprawy,
        CASE WHEN o.d_operacji < @DataOd THEN DATEADD(day, -1, @DataOd)
             ELSE DATEADD(day, DATEDIFF(day, 0, o.d_operacji), 0)
        END AS dzien,
        ISNULL(o.winien, 0) - ISNULL(o.ma, 0) AS zmiana,
        CASE
            WHEN o.nr_dowodu LIKE '%um%' THEN 'UM'
            WHEN tw.kod NOT IN ('u', 'f', 'r', 'z') THEN 'WPL'
            ELSE 'INNE'
        END AS kategoria
    FROM dbo.obroty AS o
    INNER JOIN dbo.konto_anal AS ka ON ka.ident = o.id_konta
    INNER JOIN dbo.konto AS k ON k.id = ka.id_konta
    INNER JOIN dbo.sprawa AS s ON s.ident = o.id_sprawy
    INNER JOIN dbo.firma AS f ON f.ident = s.id_firmy
    -- Połączenie z rejestrem służy tylko do rozpoznania rodzaju księgowania.
    -- Kwota zaksięgowana pochodzi z obrotu, także gdy wpłatę rozbito na kilka kont.
    LEFT JOIN dbo.zlecenia_ksiegowe AS z ON z.ident = o.id_schemat
        AND z.id_sprawy = o.id_sprawy AND z.czyus = 0 AND o.d_operacji >= @DataOd
    LEFT JOIN dbo.wplata AS wp ON wp.ident = z.id_wplaty AND wp.id_sprawy = o.id_sprawy
    LEFT JOIN dbo.typ_wplaty AS tw ON tw.ident = wp.id_kto
    WHERE o.czyus = 0
      AND k.rodzaj = 0
      AND f.typ_firmy = 1
      AND o.d_operacji < DATEADD(day, 1, @DataDo)
)
-- Cała historia sprzed okresu daje jeden zapis salda otwarcia na sprawę.
-- Dni z zerową zmianą netto zachowują saldo z poprzedniego dnia.
SELECT
    id_sprawy, dzien, SUM(zmiana) AS zmiana,
    SUM(CASE WHEN kategoria = 'WPL' THEN -zmiana ELSE 0 END) AS wplaty,
    SUM(CASE WHEN kategoria = 'UM' THEN -zmiana ELSE 0 END) AS umorzenia,
    SUM(CASE WHEN kategoria = 'INNE' THEN -zmiana ELSE 0 END) AS pozostale
INTO #WienaZmianyDzienne
FROM Ruchy
GROUP BY id_sprawy, dzien
HAVING SUM(zmiana) <> 0;

CREATE UNIQUE CLUSTERED INDEX IX_WienaZmianyDzienne
    ON #WienaZmianyDzienne (id_sprawy, dzien);

;WITH Wyzerowania AS
(
    SELECT
        d.id_sprawy,
        d.dzien, d.zmiana, d.wplaty, d.umorzenia, d.pozostale
    FROM #WienaZmianyDzienne AS d
    WHERE d.dzien >= @DataOd
      AND (SELECT SUM(h.zmiana)
           FROM #WienaZmianyDzienne AS h
           WHERE h.id_sprawy = d.id_sprawy AND h.dzien <= d.dzien) = 0
)
SELECT
    s.sygnatura AS [Sygnatura],
    dl.nazwa AS [Nazwa pierwszego dłużnika],
    CONVERT(char(10), w.dzien, 23) AS [Data wyzerowania salda],
    w.wplaty AS [Kwota zaksięgowanych wpłat],
    w.umorzenia AS [Kwota zaksięgowanych umorzeń],
    w.pozostale AS [Pozostałe księgowania netto],
    -- Powyższe trzy kwoty (Ma minus Winien) sumują się do salda sprzed tego dnia.
    -w.zmiana AS [Saldo przed dniem wyzerowania],
    -- Niezależna suma nominalnych wpłat z datą wpłaty równą dniowi wyzerowania.
    -- Daty wpłaty i księgowania mogą być różne. Każda wpłata liczona jest tu raz.
    ISNULL((SELECT SUM(wp.kwota)
            FROM dbo.wplata AS wp
            INNER JOIN dbo.typ_wplaty AS tw ON tw.ident = wp.id_kto
            WHERE wp.id_sprawy = w.id_sprawy
              AND wp.data_w >= w.dzien AND wp.data_w < DATEADD(day, 1, w.dzien)
              AND tw.kod NOT IN ('u', 'f', 'r', 'z')), 0) AS [Wpłaty w rejestrze wg daty wpłaty],
    s.ident AS [ID sprawy],
    s.nr_ewid AS [Numer ewidencyjny],
    CONVERT(char(10), MIN(w.dzien) OVER (PARTITION BY w.id_sprawy), 23) AS [Pierwsze wyzerowanie w okresie],
    CONVERT(char(10), MAX(w.dzien) OVER (PARTITION BY w.id_sprawy), 23) AS [Ostatnie wyzerowanie w okresie],
    COUNT(*) OVER (PARTITION BY w.id_sprawy) AS [Liczba wyzerowań w okresie],
    (SELECT SUM(h.zmiana)
     FROM #WienaZmianyDzienne AS h
     WHERE h.id_sprawy = w.id_sprawy) AS [Saldo na koniec okresu]
FROM Wyzerowania AS w
INNER JOIN dbo.sprawa AS s ON s.ident = w.id_sprawy
OUTER APPLY (
    SELECT TOP (1)
        LTRIM(RTRIM(REPLACE(REPLACE(ISNULL(sk.nazwisko, '') + ' ' + ISNULL(sk.imie, ''), '"', ''), ';', ''))) AS nazwa
    FROM dbo.spr_dluz AS sd
    INNER JOIN dbo.skazani AS sk ON sk.id = sd.id_dluz
    WHERE sd.id_sprawy = w.id_sprawy
    ORDER BY sd.ident
) AS dl
ORDER BY w.dzien, s.ident;

DROP TABLE #WienaZmianyDzienne;
