using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Data;
using System.Data.SqlClient;
using System.Data.Entity.Infrastructure;
using LexEnaTrs.Web;
using WienaDB.Models;
using LexEnaMeritumEntities = ImportRegression.FakeLexenaContext;
using wiena_centralEntities = ImportRegression.FakeWienaContext;

namespace ImportRegression
{
    public class FakeSet<T> : List<T>
    {
        public void AddObject(T item) { Add(item); }
        public FakeSet<T> Include(string path) { return this; }
        public FakeRefresh Context = new FakeRefresh();
    }

    public class FakeRefresh
    {
        public void Refresh(System.Data.Objects.RefreshMode mode, object entity)
        {
            if (entity == null) throw new ArgumentNullException("entity");
        }
    }

    public class ContextData
    {
        public int Saves;
        public int FailSave;
        public int Save()
        {
            Saves++;
            if (Saves == FailSave) throw new InvalidOperationException("Simulated save failure");
            int nextId = 100;
            foreach (FieldInfo field in GetType().GetFields())
            {
                IEnumerable set = field.GetValue(this) as IEnumerable;
                if (set == null) continue;
                foreach (object item in set)
                {
                    PropertyInfo id = item.GetType().GetProperty("ident") ?? item.GetType().GetProperty("Id");
                    if (id != null && id.PropertyType == typeof(int) && (int)id.GetValue(item, null) == 0)
                        id.SetValue(item, nextId++, null);
                }
            }
            return 1;
        }
    }

    public partial class FakeLexenaContext : IDisposable
    {
        public void AddToStatusSprawy(StatusSprawy value) { Data.StatusSprawy.Add(value); }
        public int SaveChanges() { return Data.Save(); }
        public void Dispose() { }
    }

    public partial class FakeWienaContext : IDisposable
    {
        public int SaveChanges() { return Data.Save(); }
        public FakeEntry Entry(object entity) { return new FakeEntry(); }
        public FakeDatabase Database = new FakeDatabase();
        public void Dispose() { }
    }

    public class FakeEntry { public EntityState State; }
    public class FakeDatabase
    {
        public int ExecuteSqlCommand(string command, params object[] parameters)
        { throw new NotSupportedException("SQL is outside the in-memory test scope."); }
    }

    /* CONTEXT_MEMBERS */

    public static class Utils
    {
        public static void LogWriter(string value) { }
    }

    public class ImportUnderTest
    {
        public int FirmaTyp = 1;
        public string errDescription = "";
        private List<errDescription> errorsCollection = new List<errDescription>();
        public List<errDescription> Errors { get { return errorsCollection; } }

        private DateTime DataZleceniaEOP(DateTime value)
        { throw new NotSupportedException("EOP accounting is outside this test scope."); }
        private decimal getZalegbyTyp(int type, FakeWienaContext context, int caseId)
        { throw new NotSupportedException("Balance calculations are outside this test scope."); }
        private int getAllZaleg(FakeWienaContext context, int caseId,
            out decimal winien, out decimal ma, out decimal energia, out decimal wdz,
            out decimal odsetki, out decimal inne, out decimal vat, out decimal kza,
            out decimal klAdw, out decimal odsKapital)
        { throw new NotSupportedException("Balance calculations are outside this test scope."); }

        /* IMPORT_MEMBERS */
    }

    public static class Regression
    {
        private static readonly DateTime DocumentDate = new DateTime(2026, 10, 1);
        private static readonly byte[] Scan = new byte[] { 37, 80, 68, 70, 1, 2, 3 };
        private static int passed;

        private static void Assert(bool condition, string message)
        { if (!condition) throw new Exception(message); }

        private static ImportUnderTest Setup(bool lexena, bool wiena)
        {
            FakeLexenaContext.Data = new LexenaData();
            FakeWienaContext.Data = new WienaData();
            if (lexena)
            {
                FakeLexenaContext.Data.Sprawa.Add(new Sprawa { id = 7, sygnatura = "AC-1/2024" });
                FakeLexenaContext.Data.NazwaStatusu.Add(new NazwaStatusu { Id = 1, Krok = 3 });
                FakeLexenaContext.Data.NazwaStatusu.Add(new NazwaStatusu { Id = 2, Krok = 10 });
                FakeLexenaContext.Data.StatusSprawy.Add(new StatusSprawy { Sprawa_id = 7, NazwaStatusu_Id = 1 });
            }
            if (wiena)
            {
                FakeWienaContext.Data.firma.Add(new firma { ident = 4, typ_firmy = 1 });
                FakeWienaContext.Data.sprawa.Add(new sprawa { ident = 42, id_firmy = 4, sygnatura = "AC-1/2024" });
            }
            return new ImportUnderTest();
        }

        private static bool Import(ImportUnderTest target, ImportUnderTest.docTypes type)
        {
            return target.addDocScan(type, Scan, "AC-1_2024.pdf", DocumentDate, DocumentDate.AddDays(1),
                0, 0, 0, 0, 0, "", 0, 0, 0, 0, "", "", "", 0, "", "", 0);
        }

        private static void AssertWienaOnlySuccess(ImportUnderTest target)
        {
            Assert(FakeLexenaContext.Data.Saves == 0, "Wiena-only import saved LexEna context.");
            Assert(FakeLexenaContext.Data.DokOdebr.Count == 0 && FakeLexenaContext.Data.DokWys.Count == 0,
                "Wiena-only import added a LexEna document.");
            Assert(FakeWienaContext.Data.Saves > 0, "Wiena import was not saved.");
            Assert(target.Errors.Count == 1 && target.Errors[0].level == ErrLevel.OK,
                "Wiena-only success must have one OK diagnostic.");
            string description = target.Errors[0].description ?? "";
            Assert(description.Contains("LexEn") && description.Contains("Wien"),
                "OK diagnostic must explain Wiena import and absent LexEna case.");
        }

        private static void RunCase(string name, Action test)
        {
            test();
            passed++;
            Console.WriteLine("PASS: " + name);
        }

        public static void Run()
        {
            RunCase("Wiena-only received document creates and links a scan", delegate {
                ImportUnderTest target = Setup(false, true);
                Assert(Import(target, ImportUnderTest.docTypes.Bezskuteczne), "Import failed.");
                AssertWienaOnlySuccess(target);
                Assert(FakeWienaContext.Data.dok_odebr.Count == 1, "Missing received document.");
                Assert(FakeWienaContext.Data.skan.Count == 1, "Missing or duplicated scan.");
                Assert(FakeWienaContext.Data.skan[0].id_dok_odebr == FakeWienaContext.Data.dok_odebr[0].ident,
                    "Scan is not linked to the imported document.");
                Assert(FakeWienaContext.Data.skan[0].skan1.SequenceEqual(Scan), "Wrong scan content.");
                Assert(FakeWienaContext.Data.status_spr.Any(s => s.id_sprawy == 42 && s.id_statusu == 30),
                    "Missing Wiena status.");
                Assert(FakeWienaContext.Data.spr_egz.Any(s => s.id_sprawy == 42 && s.data_umo == DocumentDate),
                    "Missing execution termination date.");
            });

            RunCase("Wiena-only received document updates an existing scan", delegate {
                ImportUnderTest target = Setup(false, true);
                FakeWienaContext.Data.dok_odebr.Add(new dok_odebr {
                    ident = 88, id_sprawy = 42, d_dok = DocumentDate, id_dok_typ = 55, czyus = 0 });
                skan existing = new skan { ident = 89, id_dok_odebr = 88, skan1 = new byte[] { 0 } };
                FakeWienaContext.Data.skan.Add(existing);
                Assert(Import(target, ImportUnderTest.docTypes.Bezskuteczne), "Import failed.");
                AssertWienaOnlySuccess(target);
                Assert(FakeWienaContext.Data.dok_odebr.Count == 1 && FakeWienaContext.Data.skan.Count == 1,
                    "Existing document or scan was duplicated.");
                Assert(existing.skan1.SequenceEqual(Scan) && existing.d_modyfikacji.HasValue,
                    "Existing scan was not updated.");
            });

            RunCase("Wiena-only outgoing document stores PDF content", delegate {
                ImportUnderTest target = Setup(false, true);
                Assert(Import(target, ImportUnderTest.docTypes.Zawezwanie), "Import failed.");
                AssertWienaOnlySuccess(target);
                Assert(FakeWienaContext.Data.pisma_wys.Count == 1 &&
                    FakeWienaContext.Data.pisma_wys[0].tresc_bin.SequenceEqual(Scan), "Missing outgoing PDF.");
            });

            foreach (bool hasLexena in new bool[] { false, true })
            {
                bool localHasLexena = hasLexena;
                RunCase("Missing Wiena case; LexEna present=" + hasLexena, delegate {
                    ImportUnderTest target = Setup(localHasLexena, false);
                    Assert(!Import(target, ImportUnderTest.docTypes.Bezskuteczne), "Missing case imported.");
                    Assert(target.Errors.Count == 1 && target.Errors[0].level == ErrLevel.Error && target.Errors[0].code == -704,
                        "Missing Wiena case must produce only row error -704.");
                    Assert(FakeLexenaContext.Data.Saves == 0 && FakeWienaContext.Data.Saves == 0,
                        "Missing case caused saves.");
                    FakeWienaContext.Data.firma.Add(new firma { ident = 4, typ_firmy = 1 });
                    FakeWienaContext.Data.sprawa.Add(new sprawa { ident = 42, id_firmy = 4, sygnatura = "AC-1/2024" });
                    Assert(Import(target, ImportUnderTest.docTypes.Bezskuteczne), "Following valid document failed.");
                    Assert(target.Errors.Last().level == ErrLevel.OK, "Previous error contaminated next result.");
                });
            }

            RunCase("Case in both systems retains normal import", delegate {
                ImportUnderTest target = Setup(true, true);
                Assert(Import(target, ImportUnderTest.docTypes.Bezskuteczne), "Import failed.");
                Assert(FakeLexenaContext.Data.Saves == 1 && FakeWienaContext.Data.Saves > 0,
                    "Both contexts were not saved.");
                Assert(FakeLexenaContext.Data.DokOdebr.Count == 1 && FakeWienaContext.Data.skan.Count == 1,
                    "Missing document or scan.");
                Assert(target.Errors.Last().level == ErrLevel.OK, "Missing success diagnostic.");
            });

            RunCase("Case in both systems updates an existing Wiena scan", delegate {
                ImportUnderTest target = Setup(true, true);
                FakeWienaContext.Data.dok_odebr.Add(new dok_odebr {
                    ident = 88, id_sprawy = 42, d_dok = DocumentDate, id_dok_typ = 55, czyus = 0 });
                skan existing = new skan { ident = 89, id_dok_odebr = 88, skan1 = new byte[] { 0 } };
                FakeWienaContext.Data.skan.Add(existing);
                Assert(Import(target, ImportUnderTest.docTypes.Bezskuteczne), "Import failed.");
                Assert(FakeWienaContext.Data.dok_odebr.Count == 1 && FakeWienaContext.Data.skan.Count == 1,
                    "Existing Wiena document or scan was duplicated.");
                Assert(existing.skan1.SequenceEqual(Scan) && existing.d_modyfikacji.HasValue,
                    "Existing Wiena scan was not updated.");
            });

            RunCase("Existing accounting error is not replaced by Wiena-only OK", delegate {
                ImportUnderTest target = Setup(false, true);
                Import(target, ImportUnderTest.docTypes.WniosekEgz);
                Assert(target.Errors.Any(e => e.code == -807 && e.level == ErrLevel.Error),
                    "Missing accounting error -807.");
                Assert(!target.Errors.Any(e => e.level == ErrLevel.OK || e.level == ErrLevel.Fatal),
                    "Accounting error was replaced by success or an unexpected fatal error.");
            });

            RunCase("Failed Wiena save cannot report success", delegate {
                ImportUnderTest target = Setup(false, true);
                FakeWienaContext.Data.FailSave = 1;
                Assert(!Import(target, ImportUnderTest.docTypes.Bezskuteczne), "Failed save returned success.");
                Assert(target.Errors.Count > 0 && !target.Errors.Any(e => e.level == ErrLevel.OK),
                    "Failed save emitted an OK diagnostic.");
            });

            RunCase("Failed final Wiena save cannot report success", delegate {
                ImportUnderTest successful = Setup(false, true);
                Assert(Import(successful, ImportUnderTest.docTypes.Bezskuteczne), "Control import failed.");
                int finalSave = FakeWienaContext.Data.Saves;
                Assert(finalSave > 1, "Fixture did not exercise multiple saves.");
                ImportUnderTest target = Setup(false, true);
                FakeWienaContext.Data.FailSave = finalSave;
                Assert(!Import(target, ImportUnderTest.docTypes.Bezskuteczne), "Failed final save returned success.");
                Assert(FakeWienaContext.Data.Saves == finalSave, "Final save was not exercised.");
                Assert(target.Errors.Count > 0 && !target.Errors.Any(e => e.level == ErrLevel.OK),
                    "Failed final save emitted an OK diagnostic.");
            });
            Console.WriteLine("Passed " + passed + " addDocScan regression cases (in-memory contexts; no database access).");
        }
    }
}
