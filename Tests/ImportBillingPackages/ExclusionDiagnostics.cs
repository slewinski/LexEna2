using System;
using System.Data;
using System.Data.SqlClient;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using LexEnaTrs.Web;
using LexEnaTrs.Web.Models;

// Exercises the compiled server operation, without the browser or IIS, on
// synthetic batches. All tables live in a private LocalDB tempdb.
internal static class ExclusionDiagnostics
{
    private static readonly Guid BatchId = Guid.NewGuid();
    private static readonly Guid LargeBatchId = Guid.NewGuid();
    private static Type service;
    private static string connection;
    private static int Main(string[] args)
    {
        try
        {
            if (args.Length != 2 || !Regex.IsMatch(args[1], "^LexEnaEzrmTest_[a-f0-9]{32}$"))
                throw new ArgumentException("Expected a disposable EZRM instance.");
            string bin = Path.Combine(args[0], @"LexEnaTrs.Web\bin");
            AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs e)
            {
                string path = Path.Combine(bin, new AssemblyName(e.Name).Name + ".dll");
                return File.Exists(path) ? Assembly.LoadFrom(path) : null;
            };
            service = Assembly.LoadFrom(Path.Combine(bin, "LexEnaTrs.Web.dll"))
                .GetType("LexEnaTrs.Web.LexEnaMeritumDomainService", true);
            Assembly.LoadFrom(Path.Combine(bin, "WienaDB.dll"));
            connection = @"Data Source=(localdb)\" + args[1] + ";Initial Catalog=tempdb;Integrated Security=True;Application Name=EzrmProbe";
            using (var db = new SqlConnection(connection))
            {
                db.Open();
                Seed(db, args[0]);
                Run(db, 1, "warm-up");
                foreach (int count in new[] { 5, 10, 60, 60, 10, 5 }) Run(db, count, "baseline");
                Run(db, 540, "large batch");
                ProbeDictionaryWait(db);
                ProbeBlocking(db, args[0]);
                ProbeStaleSelection(db);
                ProbeMixedRetry(db);
                ProbeUnconfiguredOffice(db);
                Sql(db, @"ALTER TRIGGER dbo.ProbeUpdates ON dbo.sprawa AFTER UPDATE AS
                    BEGIN SET NOCOUNT ON;
                        INSERT dbo.ProbeCounts SELECT COUNT(*) FROM inserted;
                        IF EXISTS (SELECT 1 FROM inserted WHERE id_symbol=111) WAITFOR DELAY '00:00:00.020';
                    END");
                foreach (int count in new[] { 5, 10, 60 }) Run(db, count, "simulated 20 ms per UPDATE");
                ProbeConcurrentBatches(db);
                ProbeRollback(db);
                ProbeSilentTriggerChanges(db);
                ProbeWienaTrigger(db, args[0]);
            }
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    private static object Sql(SqlConnection db, string sql)
    {
        using (var cmd = new SqlCommand(sql, db)) return cmd.ExecuteScalar();
    }

    // Take column names and storage types from the local model. Production
    // triggers, indexes, data volume and network latency are not reproduced.
    private static void CreateTable(SqlConnection db, string model, string table, string key)
    {
        var doc = new XmlDocument();
        doc.Load(model);
        var columns = doc.SelectNodes("//*[local-name()='StorageModels']/*[local-name()='Schema']/*[local-name()='EntityType' and @Name='" +
            table + "']/*[local-name()='Property']").Cast<XmlElement>().Select(p =>
        {
            string type = p.GetAttribute("Type");
            if (p.HasAttribute("MaxLength")) type += "(" + p.GetAttribute("MaxLength") + ")";
            if (type == "decimal") type += "(" + p.GetAttribute("Precision") + "," + p.GetAttribute("Scale") + ")";
            return "[" + p.GetAttribute("Name") + "] " + type + (p.GetAttribute("Name") == key ? " PRIMARY KEY" : " NULL");
        });
        Sql(db, "CREATE TABLE dbo.[" + table + "] (" + String.Join(",", columns) + ")");
    }

    private static void Seed(SqlConnection db, string root)
    {
        foreach (string name in new[] { "sprawa", "symbol", "firma" })
            CreateTable(db, Path.Combine(root, @"WienaDB\Models\Wiena.edmx"), name, "ident");
        CreateTable(db, Path.Combine(root, @"LexEnaTrs.Web\LexEnaMeritumModel.edmx"), "BillingImportBatch", "Id");
        Sql(db, @"CREATE TABLE dbo.BillingExclusionConfiguration(Firma int PRIMARY KEY,WienaFirmaId int);
            INSERT dbo.BillingExclusionConfiguration VALUES (1,9901);
            INSERT dbo.firma (ident,typ,aktywna,typ_firmy) VALUES (7,1,1,1),(9901,9,1,1),(9902,9,1,1);
            INSERT dbo.symbol (ident,id_firmy,oznaczenie,typ,etap) VALUES (12,7,'POC',1,1),(111,7,'EZRM',2,1);
            DECLARE @i int=1;
            WHILE @i<=640
            BEGIN
                INSERT dbo.sprawa (ident,sygnatura,rok,poz,id_symbol,d_kreacji,d_modyfikacji,kreator,modyfikator,
                    czyus,ksiega,gdzie_akta,id_firmy)
                VALUES (@i,CONCAT('POC-',@i,'/2026'),2026,@i,12,GETDATE(),GETDATE(),1,1,0,1,0,7);
                SET @i+=1;
            END;
            CREATE TABLE dbo.ProbeCounts (RowsChanged int);");
        Sql(db, @"CREATE TRIGGER dbo.ProbeUpdates ON dbo.sprawa AFTER UPDATE AS
            BEGIN SET NOCOUNT ON; INSERT dbo.ProbeCounts SELECT COUNT(*) FROM inserted; END");
        SeedBatch(db, BatchId, 1, 100);
        SeedBatch(db, LargeBatchId, 101, 540);
    }

    private static void SeedBatch(SqlConnection db, Guid id, int first, int count)
    {
        var import = new ImportSprawBilling { IdOddzial = 7, SprawaDescriptor = Enumerable.Range(first,count).Select(i =>
            new SprImportDescriptor { BatchRowNumber = i-first+1, WienaCaseId = i, id_symbol = 12, czy_ok = true,
                nr = i, rok = 2026, sygn_obciaz = "POC-" + i + "/2026", BatchAmount = 10m,
                Odbiorca = new Odbiorca { Nazwa = "Test", Nr_ewidencyjny = "EW" + i,
                    Obciazenia = new[] { new Obciazenie { Nr_dokumentu = "FV" + i, Kwota_do_zaplaty = 10m } } }
            }).ToArray() };
        using (var cmd = new SqlCommand(@"INSERT dbo.BillingImportBatch (Id,Firma,Name,SourceFileName,CreatedAt,
            CreatedBy,BranchId,SymbolId,SymbolName,FirstNumber,[Year],DocumentName,BookingDate,[Status],
            CaseCount,ImportedCount,TotalAmount,ImportXml,DistributionState)
            VALUES (@id,1,CONCAT('test-',@first),'test.xml',GETDATE(),1,7,12,'POC',@first,2026,'PK',GETDATE(),'Completed',
                @count,@count,@count*10,@xml,'Planning')", db))
        {
            cmd.Parameters.AddWithValue("@id", id);
            cmd.Parameters.AddWithValue("@first", first);
            cmd.Parameters.AddWithValue("@count", count);
            cmd.Parameters.Add("@xml", SqlDbType.NVarChar, -1).Value = Utils.SerializeToString(import, typeof(ImportSprawBilling));
            cmd.ExecuteNonQuery();
        }
    }

    private static void Reset(SqlConnection db)
    {
        Sql(db, @"UPDATE dbo.sprawa SET id_symbol=12,ksiega=1,poz=ident,sygnatura=CONCAT('POC-',ident,'/2026'),
                id_kancelarii=NULL,czyus=0,rok=2026,id_firmy=7,d_modyfikacji='20000101',kwota=123.45,korekta=7.11;
            UPDATE dbo.BillingExclusionConfiguration SET WienaFirmaId=9901;
            DELETE dbo.ProbeCounts; UPDATE dbo.BillingImportBatch SET DistributionXml=N'<proposal/>';");
    }

    private static string Exclude(int count)
    {
        return Exclude(BatchId, Enumerable.Range(1,count).ToArray());
    }

    private static string Exclude(Guid batchId, int[] ids)
    {
        using (var instance = (IDisposable)Activator.CreateInstance(service))
            return (string)service.GetMethod("ExcludeBillingImportBatchCases").Invoke(instance,
                new object[] { batchId, 1, ids });
    }

    private static void CheckWrites(SqlConnection db, int statements, int rows)
    {
        int actual = (int)Sql(db, "SELECT COUNT(*) FROM dbo.ProbeCounts");
        int affected = (int)Sql(db, "SELECT ISNULL(SUM(RowsChanged),0) FROM dbo.ProbeCounts");
        if (actual != statements || affected != rows)
            throw new Exception(String.Format("Expected {0} UPDATE(s) affecting {1} rows, observed {2} affecting {3}.",
                statements, rows, actual, affected));
        Console.WriteLine("Observed UPDATEs={0}, affected rows={1}", actual, affected);
    }

    private static void Run(SqlConnection db, int count, string label)
    {
        Reset(db);
        string original = (string)Sql(db, "SELECT ImportXml FROM dbo.BillingImportBatch WHERE FirstNumber=" + (count > 100 ? 101 : 1));
        var timer = Stopwatch.StartNew();
        string value = count > 100 ? Exclude(LargeBatchId, Enumerable.Range(101,count).Reverse().ToArray()) : Exclude(count);
        timer.Stop();
        if (!value.StartsWith("<")) throw new Exception(value);
        CheckWrites(db, 1, count);
        int changed = (int)Sql(db, @"SELECT COUNT(*) FROM dbo.sprawa WHERE id_symbol=111 AND id_kancelarii=9901
            AND rok=2026 AND ksiega=2 AND d_modyfikacji>'20000101' AND kwota=123.45 AND korekta=7.11
            AND sygnatura=CONCAT('EZRM-',poz,'/2026') AND poz=ident-" + (count > 100 ? 100 : 0));
        if (changed != count || (int)Sql(db, "SELECT COUNT(*) FROM dbo.BillingImportBatch WHERE DistributionXml IS NULL") != 1 ||
            (string)Sql(db, "SELECT ImportXml FROM dbo.BillingImportBatch WHERE DistributionXml IS NULL") != original)
            throw new Exception("Unexpected persisted exclusion result.");
        Console.WriteLine("{0}: cases={1}, time={2} ms, returned XML={3} chars", label, count, timer.ElapsedMilliseconds, value.Length);
    }

    private static void ProbeDictionaryWait(SqlConnection db)
    {
        Reset(db);
        using (var blocker = new SqlConnection(connection))
        {
            blocker.Open();
            int spid = (int)Sql(blocker, "SELECT CONVERT(int,@@SPID)");
            using (var tx = blocker.BeginTransaction())
            {
                new SqlCommand("UPDATE dbo.symbol SET etap=2 WHERE ident=111", blocker, tx).ExecuteNonQuery();
                Task<string> request = Task.Factory.StartNew(() => Exclude(60));
                try
                {
                    if (!SpinWait.SpinUntil(() => Sql(db, "SELECT TOP 1 wait_type FROM sys.dm_exec_requests WHERE blocking_session_id=" + spid) != null,
                        TimeSpan.FromSeconds(5)))
                        throw new Exception("No wait observed on the EZRM dictionary.");
                    // Fail immediately if the exclusion already holds a lock on sprawa.
                    Sql(db, "SELECT ident FROM dbo.sprawa WITH (READCOMMITTEDLOCK, NOWAIT) WHERE ident=100");
                }
                finally { tx.Rollback(); }
                if (!request.Result.StartsWith("<")) throw new Exception(request.Result);
                CheckWrites(db, 1, 60);
                Console.WriteLine("Waiting for the EZRM symbol does not block reading another case.");
            }
        }
    }

    private static void ProbeBlocking(SqlConnection db, string root)
    {
        Reset(db);
        using (var blocker = new SqlConnection(connection))
        {
            blocker.Open();
            int spid = (int)Sql(blocker, "SELECT CONVERT(int,@@SPID)");
            using (var tx = blocker.BeginTransaction())
            {
                // This case is outside the selection of 1..60.
                new SqlCommand("UPDATE dbo.sprawa SET skrot='busy' WHERE ident=100", blocker, tx).ExecuteNonQuery();
                Task<string> request = Task.Factory.StartNew(() => Exclude(60));
                try
                {
                    var timer = Stopwatch.StartNew();
                    string wait = null;
                    while (!request.IsCompleted && timer.ElapsedMilliseconds < 5000 && wait == null)
                    {
                        Thread.Sleep(50);
                        wait = Sql(db, "SELECT TOP 1 wait_type FROM sys.dm_exec_requests WHERE blocking_session_id=" + spid) as string;
                    }
                    if (request.IsCompleted) throw new Exception("Exclusion finished during blocking probe: " +
                        (request.Result.StartsWith("<") ? "success" : request.Result));
                    Console.WriteLine("Unselected row locked: wait={0}", wait ?? "none observed");
                    string script = Path.Combine(root, @"SQL\ImportBillingPackages\Diagnostics\Diagnose_EZRM_Wiena.sql");
                    bool foundBlocker = false;
                    using (var cmd = new SqlCommand(File.ReadAllText(script), db))
                    {
                        cmd.CommandTimeout = 5;
                        using (var reader = cmd.ExecuteReader())
                        {
                            while (reader.Read())
                                if (reader["BlokujacySPID"] != DBNull.Value && Convert.ToInt32(reader["BlokujacySPID"]) == spid)
                                {
                                    Console.WriteLine("Diagnostic script: {0}, mode {1}, state {2}, wait {3}, blocker identified",
                                        reader["Zasob"], reader["TrybBlokady"], reader["StanBlokady"], reader["TypOczekiwania"]);
                                    foundBlocker = true;
                                }
                            while (reader.NextResult())
                                while (reader.Read())
                                    if (reader.GetName(0) == "NumerBledu") throw new Exception("SQL diagnostic query failed.");
                        }
                    }
                    if (!foundBlocker) throw new Exception("Blocking session not reported by the diagnostic script.");
                }
                finally { tx.Rollback(); }
                if (!request.Result.StartsWith("<")) throw new Exception(request.Result);
                int changed = (int)Sql(db, "SELECT COUNT(*) FROM dbo.sprawa WHERE id_symbol=111");
                if (changed != 60) throw new Exception("Unexpected result after releasing lock.");
                Console.WriteLine("After release: {0} EZRM", changed);
            }
        }
    }

    private static void ProbeStaleSelection(SqlConnection db)
    {
        foreach (string change in new[] {
            "id_kancelarii=9901", "czyus=1", "id_firmy=8", "rok=2025", "id_symbol=999", "id_symbol=NULL",
            "sygnatura='POC-54/2026'", "sygnatura='poc-55/2026'", "sygnatura='POC-55/2026 '", "ident=655" })
        {
            Reset(db);
            Sql(db, "UPDATE dbo.sprawa SET " + change + " WHERE ident=55; DELETE dbo.ProbeCounts;");
            CheckRejected(db, change);
            if (change == "ident=655") Sql(db, "UPDATE dbo.sprawa SET ident=55 WHERE ident=655");
        }
        foreach (int maximum in new[] { 999999, Int32.MaxValue })
        {
            Reset(db);
            Sql(db, "UPDATE dbo.sprawa SET id_symbol=111,poz=" + maximum + " WHERE ident=640; DELETE dbo.ProbeCounts;");
            CheckRejected(db, "out-of-range next number after " + maximum);
        }
        Console.WriteLine("Stale cases, exact source signatures, missing case, overflow: no partial writes or invalidated proposals.");
    }

    private static void CheckRejected(SqlConnection db, string scenario)
    {
        string result = Exclude(60);
        if (result.StartsWith("<") || (int)Sql(db, "SELECT COUNT(*) FROM dbo.sprawa WHERE ident<=60 AND id_symbol=111") != 0 ||
            (int)Sql(db, "SELECT COUNT(*) FROM dbo.BillingImportBatch WHERE DistributionXml=N'<proposal/>'") != 2)
            throw new Exception("Expected rejection without mutation: " + scenario);
        CheckWrites(db, 0, 0);
    }

    private static void ProbeMixedRetry(SqlConnection db)
    {
        Reset(db);
        // Duplicated, deleted positions still count. A different year cannot advance this counter.
        Sql(db, @"UPDATE dbo.sprawa SET id_symbol=111,ksiega=2,poz=700,czyus=1,sygnatura='EZRM-700/2026' WHERE ident IN (638,639);
            UPDATE dbo.sprawa SET id_symbol=111,ksiega=2,poz=900,rok=2025,sygnatura='EZRM-900/2025' WHERE ident=640;
            DELETE dbo.ProbeCounts;");
        string value = Exclude(BatchId, new[] { 6, 3, 5 });
        if (!value.StartsWith("<")) throw new Exception(value);
        CheckWrites(db, 1, 3);
        Sql(db, @"UPDATE dbo.BillingExclusionConfiguration SET WienaFirmaId=9902;
            UPDATE dbo.BillingImportBatch SET DistributionXml=N'<fresh/>' WHERE FirstNumber=1;
            SELECT ident,d_modyfikacji INTO dbo.ProbeCommitted FROM dbo.sprawa WHERE ident IN (3,5,6);
            DELETE dbo.ProbeCounts;");
        value = Exclude(BatchId, new[] { 3, 6, 5 });
        if (!value.StartsWith("<")) throw new Exception(value);
        CheckWrites(db, 0, 0);
        if ((int)Sql(db, "SELECT COUNT(*) FROM dbo.BillingImportBatch WHERE FirstNumber=1 AND DistributionXml=N'<fresh/>'") != 1)
            throw new Exception("A retry invalidated a newer distribution proposal.");
        value = Exclude(BatchId, new[] { 8, 3, 1, 5 });
        if (!value.StartsWith("<")) throw new Exception(value);
        CheckWrites(db, 1, 2);
        int matched = (int)Sql(db, @"SELECT COUNT(*) FROM dbo.sprawa s
            JOIN (VALUES (3,701,9901),(5,702,9901),(6,703,9901),(1,704,9902),(8,705,9902))
                v(id,number,office) ON s.ident=v.id AND s.poz=v.number AND s.id_kancelarii=v.office
            WHERE s.id_symbol=111 AND s.rok=2026 AND s.sygnatura=CONCAT('EZRM-',v.number,'/2026')");
        if (matched != 5 || (int)Sql(db, @"SELECT COUNT(*) FROM dbo.sprawa s JOIN dbo.ProbeCommitted c ON s.ident=c.ident
            WHERE s.d_modyfikacji=c.d_modyfikacji") != 3 ||
            (int)Sql(db, "SELECT COUNT(*) FROM dbo.BillingImportBatch WHERE FirstNumber=1 AND DistributionXml IS NULL") != 1 ||
            (int)Sql(db, @"SELECT COUNT(*) FROM dbo.sprawa WHERE ident IN (638,639)
            AND czyus=1 AND poz=700 AND sygnatura='EZRM-700/2026'") != 2)
            throw new Exception("Retry changed numbering, office assignments or historical duplicates.");
        Console.WriteLine("Retry + mixed selection: original offices retained, contiguous new signatures after deleted duplicate maxima.");
    }

    private static void ProbeUnconfiguredOffice(SqlConnection db)
    {
        Reset(db);
        Sql(db, @"UPDATE dbo.BillingExclusionConfiguration SET WienaFirmaId=NULL;
            UPDATE dbo.sprawa SET id_kancelarii=0 WHERE ident=2; DELETE dbo.ProbeCounts;");
        string value = Exclude(2);
        if (!value.StartsWith("<")) throw new Exception(value);
        CheckWrites(db, 1, 2);
        if ((int)Sql(db, @"SELECT COUNT(*) FROM dbo.sprawa WHERE id_symbol=111 AND
            ((ident=1 AND id_kancelarii IS NULL) OR (ident=2 AND id_kancelarii=0))") != 2)
            throw new Exception("Without a default the persisted office must remain NULL or zero as originally stored.");
    }

    private static void ProbeConcurrentBatches(SqlConnection db)
    {
        Reset(db);
        using (var start = new Barrier(2))
        {
            var requests = new[] { BatchId, LargeBatchId }.Select(id => Task.Factory.StartNew(() =>
            {
                if (!start.SignalAndWait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Concurrent test did not start.");
                return Exclude(id, Enumerable.Range(id == BatchId ? 1 : 101, 60).ToArray());
            }, TaskCreationOptions.LongRunning)).ToArray();
            Task.WaitAll(requests);
            foreach (var request in requests)
                if (!request.Result.StartsWith("<")) throw new Exception(request.Result);
        }
        CheckWrites(db, 2, 120);
        if ((int)Sql(db, @"SELECT COUNT(DISTINCT poz) FROM dbo.sprawa WHERE id_symbol=111 AND rok=2026 AND id_firmy=7
            AND poz BETWEEN 1 AND 120 AND sygnatura=CONCAT('EZRM-',poz,'/2026') AND id_kancelarii=9901") != 120 ||
            (int)Sql(db,"SELECT COUNT(*) FROM dbo.BillingImportBatch WHERE DistributionXml IS NULL") != 2)
            throw new Exception("Concurrent batches generated duplicate or missing numbers, or retained a stale proposal.");
        Console.WriteLine("Concurrent batches: two groups of 60 in the same branch, year and symbol produced positions 1..120.");
    }

    private static void ProbeRollback(SqlConnection db)
    {
        Reset(db);
        // The sequence survives rollback and proves the full set reached the trigger.
        Sql(db, "CREATE SEQUENCE dbo.ProbeCounter AS int START WITH 1 INCREMENT BY 1");
        Sql(db, @"ALTER TRIGGER dbo.ProbeUpdates ON dbo.sprawa AFTER UPDATE AS
            BEGIN SET NOCOUNT ON;
                IF (SELECT COUNT(*) FROM inserted WHERE id_symbol=111 AND id_kancelarii=9901) = 60
                BEGIN
                    DECLARE @seq int = NEXT VALUE FOR dbo.ProbeCounter;
                    THROW 51000, 'Simulated failure in a multirow UPDATE', 1;
                END;
            END");
        string value = Exclude(60);
        int statements = (int)Sql(db, "SELECT NEXT VALUE FOR dbo.ProbeCounter") - 1;
        int changed = (int)Sql(db, @"SELECT COUNT(*) FROM dbo.sprawa WHERE id_symbol<>12 OR ksiega<>1 OR poz<>ident
            OR sygnatura<>CONCAT('POC-',ident,'/2026') OR id_kancelarii IS NOT NULL");
        if (value.StartsWith("<") || statements != 1 || changed != 0 ||
            (int)Sql(db,"SELECT COUNT(*) FROM dbo.BillingImportBatch WHERE DistributionXml=N'<proposal/>'") != 2)
            throw new Exception("Did not observe the expected full rollback.");
        Console.WriteLine("Simulated multirow UPDATE failure: 0 persisted changes, proposal retained. Server response: {0}", value);
    }

    private static void ProbeSilentTriggerChanges(SqlConnection db)
    {
        Reset(db);
        Sql(db, "DROP TRIGGER dbo.ProbeUpdates");
        Sql(db, "ALTER SEQUENCE dbo.ProbeCounter RESTART WITH 1");
        // The trigger first skips one case, then changes only the case of one signature.
        Sql(db, @"CREATE TRIGGER dbo.ProbePartial ON dbo.sprawa INSTEAD OF UPDATE AS
            BEGIN SET NOCOUNT ON;
                DECLARE @seq int = NEXT VALUE FOR dbo.ProbeCounter;
                UPDATE s SET id_symbol=i.id_symbol, ksiega=i.ksiega, rok=i.rok, poz=i.poz,
                    sygnatura=CASE WHEN @seq=2 AND i.ident=55 THEN LOWER(i.sygnatura) ELSE i.sygnatura END,
                    id_kancelarii=i.id_kancelarii,d_modyfikacji=i.d_modyfikacji
                FROM dbo.sprawa s JOIN inserted i ON s.ident=i.ident WHERE @seq<>1 OR s.ident<>55;
            END");
        foreach (string scenario in new[] { "skipped one case", "changed one signature to lowercase" })
        {
            string value = Exclude(60);
            if (!value.Contains("Nie potwierdzono zapisu wszystkich sygnatur") ||
                (int)Sql(db, "SELECT COUNT(*) FROM dbo.sprawa WHERE id_symbol=111 OR id_kancelarii IS NOT NULL") != 0 ||
                (int)Sql(db, "SELECT COUNT(*) FROM dbo.BillingImportBatch WHERE DistributionXml=N'<proposal/>'") != 2)
                throw new Exception("Did not detect and roll back a trigger change (" + scenario + ").");
            Console.WriteLine("INSTEAD OF UPDATE {0}: 0 persisted changes, proposal retained.", scenario);
        }
        if ((int)Sql(db, "SELECT NEXT VALUE FOR dbo.ProbeCounter") != 3)
            throw new Exception("Expected two trigger executions.");
    }

    private static void ProbeWienaTrigger(SqlConnection db, string root)
    {
        Sql(db, "DROP TRIGGER dbo.ProbePartial");
        Reset(db);
        // The archive fields in Wiena.edmx are varchar(30), not numeric columns.
        // Only the two history tables are absent from this model.
        Sql(db, @"CREATE TABLE dbo.log_table (d_usniecia datetime, kto_usun nvarchar(128),
                kto_usun_domena nvarchar(128), tabela varchar(50), ident_wiersza int,
                id_sprawy int, opis varchar(256) NOT NULL, opr_sid int);
            CREATE TABLE dbo.log_spr_kance (id_sprawy int, id_kancelarii int NOT NULL,
                d_przypisania datetime NOT NULL, sposob char(1), aktualna bit, kreator_sid int, d_kreacji datetime);
            UPDATE dbo.sprawa SET modyfikator=-1,
                data_lexena=CASE WHEN ident%2=0 THEN DATEADD(day,ident,'20200101') END,
                sygnatura=CASE WHEN ident<>62 THEN sygnatura END,
                arch_paczka=CASE ident WHEN 1 THEN 'A-7' WHEN 61 THEN '0' WHEN 63 THEN 'A-7' END,
                arch_teczka=CASE ident WHEN 61 THEN '' WHEN 63 THEN '4' END,
                id_kancelarii=CASE ident WHEN 61 THEN 0 WHEN 65 THEN 9902 WHEN 66 THEN 9901 END;
            INSERT dbo.log_spr_kance
                SELECT ident,ISNULL(id_kancelarii,0),'20000101','I',1,0,'20000101' FROM dbo.sprawa WHERE ident<=66;");
        Sql(db, "CREATE TRIGGER dbo.sprawa_iu_tr ON dbo.sprawa FOR UPDATE AS BEGIN SET NOCOUNT ON; END");
        string script = File.ReadAllText(Path.Combine(root, @"SQL\ImportBillingPackages\008_SprawaTrigger_Wiena.sql"));
        string[] batches = Regex.Split(script, @"^\s*GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        Sql(db, "DISABLE TRIGGER dbo.sprawa_iu_tr ON dbo.sprawa");
        CheckTriggerGuard(db, batches, "is_disabled=1");
        Sql(db, @"ENABLE TRIGGER dbo.sprawa_iu_tr ON dbo.sprawa;
            EXEC sys.sp_settriggerorder N'dbo.sprawa_iu_tr', N'First', N'UPDATE'");
        CheckTriggerGuard(db, batches, "OBJECTPROPERTY(object_id,'ExecIsFirstUpdateTrigger')=1");
        Sql(db, "EXEC sys.sp_settriggerorder N'dbo.sprawa_iu_tr', N'None', N'UPDATE'");
        for (int pass = 0; pass < 2; pass++)
            foreach (string batch in batches)
                if (!String.IsNullOrWhiteSpace(batch)) Sql(db, batch);

        // A failure in a history table must also roll back changes to sprawa,
        // deactivation of old assignments and any signature logs already inserted.
        Sql(db, @"ALTER TABLE dbo.log_spr_kance ADD CONSTRAINT ProbeNo55
            CHECK (id_sprawy<>55 OR id_kancelarii<>9901)");
        string value = Exclude(60);
        if (!value.Contains("ProbeNo55") || (int)Sql(db, "SELECT COUNT(*) FROM dbo.log_table") != 0 ||
            (int)Sql(db, "SELECT COUNT(*) FROM dbo.log_spr_kance WHERE aktualna<>1 OR sposob<>'I'") != 0 ||
            (int)Sql(db, @"SELECT COUNT(*) FROM dbo.sprawa WHERE ident<=60 AND id_symbol=12 AND modyfikator=-1
                AND id_kancelarii IS NULL AND sygnatura=CONCAT('POC-',ident,'/2026')") != 60 ||
            (int)Sql(db, "SELECT COUNT(*) FROM dbo.BillingImportBatch WHERE DistributionXml=N'<proposal/>'") != 2)
            throw new Exception("Incomplete rollback after a Wiena office history failure: " + value.Substring(0, Math.Min(value.Length, 200)));
        Sql(db, "ALTER TABLE dbo.log_spr_kance DROP CONSTRAINT ProbeNo55");
        Console.WriteLine("Wiena trigger: failure writing one office log rolled back cases and both histories.");

        for (int pass = 0; pass < 2; pass++)
        {
            value = Exclude(60);
            if (!value.StartsWith("<")) throw new Exception(value);
            if ((int)Sql(db, "SELECT COUNT(*) FROM dbo.log_table") != 60 ||
                (int)Sql(db, @"SELECT COUNT(DISTINCT id_sprawy) FROM dbo.log_table
                    WHERE id_sprawy BETWEEN 1 AND 60 AND tabela='sprawa' AND ident_wiersza=id_sprawy
                    AND opis=CONCAT('Zmiana: sygnatury POC-',id_sprawy,'/2026 na EZRM-',id_sprawy,'/2026')") != 60 ||
                (int)Sql(db, "SELECT COUNT(*) FROM dbo.log_spr_kance") != 126 ||
                (int)Sql(db, "SELECT COUNT(*) FROM dbo.log_spr_kance WHERE id_sprawy<=60 AND sposob='I' AND aktualna=0") != 60 ||
                (int)Sql(db, @"SELECT COUNT(DISTINCT s.ident) FROM dbo.sprawa s JOIN dbo.log_spr_kance h ON h.id_sprawy=s.ident
                    WHERE s.ident<=60 AND s.modyfikator>=0 AND h.id_kancelarii=9901 AND h.sposob='U' AND h.aktualna=1
                    AND (h.d_przypisania=s.data_lexena OR (s.data_lexena IS NULL
                        AND ABS(DATEDIFF(second,h.d_przypisania,h.d_kreacji))<=1))") != 60)
                throw new Exception("Expected exactly one signature and office change per case, including after retry.");
        }
        Console.WriteLine("Wiena trigger: 60 distinct signature logs and 60 office changes, no duplicates after retry.");
        ProbeOtherWienaUpdates(db);
    }

    private static void CheckTriggerGuard(SqlConnection db, string[] batches, string condition)
    {
        bool rejected = false;
        foreach (string batch in batches)
        {
            if (String.IsNullOrWhiteSpace(batch)) continue;
            try { Sql(db, batch); }
            catch (SqlException ex)
            {
                if (!ex.Message.Contains("Niestandardowa konfiguracja")) throw;
                rejected = true;
            }
        }
        if (!rejected || (int)Sql(db, "SELECT COUNT(*) FROM sys.triggers WHERE object_id=OBJECT_ID('dbo.sprawa_iu_tr') AND " + condition) != 1)
            throw new Exception("Script 008 did not preserve the original trigger state: " + condition);
    }

    private static void ProbeOtherWienaUpdates(SqlConnection db)
    {
        // One non-EZRM statement with different combinations of changes per row.
        Sql(db, @"UPDATE dbo.sprawa SET
                sygnatura=CASE ident WHEN 61 THEN 'X-7/2026' WHEN 62 THEN 'X-8/2026' WHEN 63 THEN NULL ELSE sygnatura END,
                arch_paczka=CASE ident WHEN 62 THEN '15' WHEN 63 THEN 'A-8' WHEN 64 THEN '0' END,
                arch_teczka=CASE ident WHEN 62 THEN '14' WHEN 63 THEN '4' WHEN 64 THEN '' END,
                id_kancelarii=CASE WHEN ident IN (62,66) THEN 9902 END
            WHERE ident BETWEEN 61 AND 66;
            UPDATE dbo.sprawa SET sygnatura=sygnatura, id_kancelarii=id_kancelarii WHERE ident BETWEEN 61 AND 66;
            UPDATE dbo.sprawa SET sygnatura='none' WHERE 1=0;
            UPDATE dbo.sprawa SET arch_teczka='15' WHERE ident=62;");
        if ((int)Sql(db, @"SELECT COUNT(*) FROM dbo.sprawa WHERE ident BETWEEN 61 AND 66
                AND modyfikator>=0 AND d_modyfikacji>'20000101'") != 6 ||
            (int)Sql(db, "SELECT COUNT(*) FROM dbo.log_table") != 66 ||
            (int)Sql(db, @"SELECT COUNT(*) FROM (VALUES
                (61,'Zmiana: sygnatury POC-61/2026 na X-7/2026'),
                (62,'Zmiana: sygnatury <NULL> na X-8/2026'),
                (63,'Zmiana: sygnatury POC-63/2026 na <NULL>'),
                (62,'Zmiana: paczki 0 na 15 teczki z 0 na 14'),
                (63,'Zmiana: paczki A-7 na A-8 teczki z 4 na 4'),
                (62,'Zmiana: paczki 15 na 15 teczki z 14 na 15')) expected(id,opis)
                WHERE EXISTS (SELECT 1 FROM dbo.log_table l WHERE l.id_sprawy=expected.id
                    AND l.ident_wiersza=expected.id AND l.opis=expected.opis)") != 6 ||
            (int)Sql(db, "SELECT COUNT(*) FROM dbo.log_spr_kance") != 129 ||
            (int)Sql(db, @"SELECT COUNT(DISTINCT s.ident) FROM dbo.sprawa s JOIN dbo.log_spr_kance h ON h.id_sprawy=s.ident
                WHERE s.ident BETWEEN 61 AND 66 AND h.aktualna=1 AND h.id_kancelarii=ISNULL(s.id_kancelarii,0)
                    AND h.sposob=CASE WHEN s.ident IN (62,65,66) THEN 'U' ELSE 'I' END") != 6 ||
            (int)Sql(db, "SELECT COUNT(*) FROM dbo.log_spr_kance WHERE aktualna=1") != 66)
            throw new Exception("Unexpected archive, signature or office history after mixed updates outside EZRM.");
        Console.WriteLine("Wiena trigger: mixed updates, archive text, NULLs, office removal, one-row and no-op updates passed.");
    }
}
