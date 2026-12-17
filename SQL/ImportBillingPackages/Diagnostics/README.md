# Diagnostyka wykluczeń EZRM

## Podczas oczekiwania na odpowiedź

1. Zanotować godzinę kliknięcia, liczbę wybranych spraw i liczbę spraw w paczce. Nie ponawiać zapisu w trakcie oczekiwania.
2. W osobnej sesji w bazie **Wiena** uruchomić [Diagnose_EZRM_Wiena.sql](Diagnose_EZRM_Wiena.sql). Po kilku sekundach powtórzyć odczyt. Skrypt nie zmienia danych. Widoczność innych sesji zależy od uprawnień do widoków diagnostycznych serwera.
3. Porównać obie próbki z godziną zdarzenia. Wiersz z trybem `X`, zasobem `OBJECT`, stanem `WAIT` i oczekiwaniem `LCK_M_X` wskazuje na żądanie wyłącznej blokady tabeli. `BlokujacySPID` wskazuje sesję, na którą czeka żądanie. Samo `GRANT` oznacza już uzyskaną blokadę. Sesja może mieć kilka wierszy. Numer sesji i rodzaj blokady same w sobie nie identyfikują aplikacji.
4. Jeżeli blokada została uzyskana, sprawdzić, czy zmieniają się czasy i liczba wykonań wyzwalaczy `UPDATE`. Są to statystyki zbiorcze wszystkich sesji. Porównywać przy tym samym czasie `PlanOd`. Brak widocznej blokady w próbce nie wyklucza wcześniejszego oczekiwania lub błędu.
5. Zestawić godzinę z logami IIS i aplikacji dla operacji `ExcludeBillingImportBatchCases` oraz, jeśli są dostępne, danymi SQL Server o zakleszczeniach i błędach. Sprawdzić czas obsługi, status HTTP i wynik operacji. Metoda może zwrócić błąd jako tekst również przy HTTP 200. Po zakończeniu operacji odświeżyć paczkę i sprawdzić aktualne sygnatury.

## Sprawdzenie zapisu historii

Końcowe wyniki skryptu pokazują liczbę czynnych indeksów zaczynających się od `log_spr_kance.id_sprawy` i wyzwalacze na obu tabelach historii. Wynik 0 dla indeksów uzasadnia sprawdzenie planu wykonania aktualizacji `log_spr_kance`. Przy poprzednim zapisie pojedynczym to zapytanie mogło być wykonywane osobno dla każdej zmiany kancelarii. Skrypt nie tworzy indeksu. Wyzwalacze tabel historii muszą obsługiwać zmiany wielu wierszy w jednym poleceniu.

## Próba lokalna

[Run-ExclusionDiagnostics.ps1](../../../Tests/ImportBillingPackages/Run-ExclusionDiagnostics.ps1) korzysta ze skompilowanej biblioteki Web z VS2015, .NET Framework i SQL Server LocalDB. Tworzy i usuwa osobną instancję z syntetycznymi tabelami w tempdb. Oba konteksty Entity Framework wskazują tę instancję. Skrypt nie korzysta z połączeń aplikacji. Uruchomienie z katalogu repozytorium odbywa się poleceniem `.\Tests\ImportBillingPackages\Run-ExclusionDiagnostics.ps1`.

Próba mierzy czas metody serwerowej dla 5, 10 i 60 spraw z tej samej paczki 100 pozycji oraz dla osobnej paczki 540 spraw. Testowy wyzwalacz zlicza polecenia `UPDATE` i zmienione wiersze. Dodatkowy pomiar symuluje 20 ms opóźnienia na każde polecenie.

Testy sprawdzają między innymi następujące zachowania.

- Oczekiwanie na słownik symboli pozostawia inne sprawy dostępne do odczytu. Zajęta przez inną transakcję sprawa spoza zaznaczenia nadal może opóźnić uzyskanie blokady tabeli.
- Jedno polecenie aktualizuje wszystkie nowe wykluczenia. Dwie równoległe paczki po 60 spraw otrzymują 120 kolejnych numerów dla tego samego oddziału, symbolu i roku.
- Ponowienie zachowuje numery i kancelarie zapisanych wykluczeń. Nowe numery zaczynają się po największym zajętym numerze, nawet gdy występuje on wielokrotnie lub sprawę usunięto.
- Nieaktualna sprawa, przekroczenie limitu numeru lub błąd wyzwalacza pozostawiają całe zaznaczenie i propozycję podziału bez zmian. Test symuluje także pominięcie wiersza i zmianę wielkości liter w sygnaturze przez wyzwalacz.
- Osobna próba wykonuje [008_SprawaTrigger_Wiena.sql](../008_SprawaTrigger_Wiena.sql) na testowych tabelach. Sprawdza ochronę wyłączonego wyzwalacza i ustawienia FIRST, dwukrotne wykonanie skryptu, historię 60 spraw, ponowienie zapisu oraz wycofanie zmian po błędzie tabeli historii. Dodatkowo sprawdza aktualizacje spoza EZRM, w tym tekstowe kody archiwum i usunięcie przypisania kancelarii.

Pomiar obejmuje zwrot XML paczki. Nie obejmuje Silverlight, IIS, sieci ani rzeczywistych indeksów, obciążenia i wyzwalaczy produkcyjnych. Do ustalenia przyczyny konkretnego zdarzenia służą pomiary z czasu jego wystąpienia.
