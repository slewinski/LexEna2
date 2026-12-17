using System;
using System.Collections.Generic;
using System.Data;
using System.Data.EntityClient;
using System.Data.Entity.Infrastructure;
using System.Data.Objects;
using System.Data.SqlClient;
using System.Linq;
using System.ServiceModel.DomainServices.Server;
using System.Xml.Linq;
using LexEnaTrs.Web.Models;
using WienaDB.Models;

namespace LexEnaTrs.Web
{
    public partial class LexEnaMeritumDomainService
    {
        private const string BillingDistributionExclusionSymbol = "EZRM";

        [Invoke, RequiresAuthentication]
        public string ExcludeBillingImportBatchCases(Guid batchId, int firma, int[] caseIds)
        {
            bool wienaCommitStarted = false;
            try
            {
                BillingImportBatch batch = FindDistributionBatch(batchId, firma);
                var lexConnection = (EntityConnection)ObjectContext.Connection;
                if (lexConnection.State != ConnectionState.Open) lexConnection.Open();
                // The same package lock used by approval prevents an exclusion from
                // racing its Planning -> Processing claim or another exclusion.
                using (var lexTransaction = lexConnection.BeginTransaction(IsolationLevel.Serializable))
                {
                    ObjectContext.ExecuteStoreCommand(
                        "SELECT Id FROM dbo.BillingImportBatch WITH (UPDLOCK, HOLDLOCK) WHERE Id = @id AND Firma = @firma",
                        new SqlParameter("@id", batchId), new SqlParameter("@firma", firma));
                    ObjectContext.Refresh(RefreshMode.StoreWins, batch);
                    ImportSprawBilling import = ReadBatchXml(batch.ImportXml);
                    string selection = ValidateBillingExclusionSelection(batch, import, caseIds);
                    int? exclusionOfficeId = ReadBillingExclusionOffice(batch.Firma);
                    int excluded = ExecuteBillingExclusion(batch, selection, caseIds.Length, exclusionOfficeId, out wienaCommitStarted);

                    // The source XML retains the original registration signatures.
                    // EZRM is durable in Wiena itself; stale proposals are also checked
                    // against the live symbols by approval if this local commit fails.
                    // A replay of already committed exclusions must not erase a newer proposal.
                    if (excluded > 0 && ObjectContext.ExecuteStoreCommand(
                        "UPDATE dbo.BillingImportBatch SET DistributionXml = NULL, DistributionUpdatedAt = NULL " +
                        "WHERE Id = @id AND Firma = @firma AND DistributionState = N'Planning' AND Status IN (N'Completed', N'Partial')",
                        new SqlParameter("@id", batchId), new SqlParameter("@firma", firma)) != 1)
                        throw new InvalidOperationException("Nie potwierdzono odświeżenia propozycji po wykluczeniu spraw.");
                    lexTransaction.Commit();
                }
                return GetBillingImportBatchDisplayXml(batch);
            }
            catch (Exception ex)
            {
                if (wienaCommitStarted)
                    return "Błąd: Nie potwierdzono pełnego wyniku wykluczenia. Odśwież paczkę i sprawdź sygnatury EZRM przed dalszą pracą. " + ex.Message;
                return BatchError(ex);
            }
        }

        private static string ValidateBillingExclusionSelection(BillingImportBatch batch,
            ImportSprawBilling import, int[] caseIds)
        {
            if (batch == null || (batch.Status != "Completed" && batch.Status != "Partial") || batch.DistributionState != "Planning")
                throw new InvalidOperationException("Wykluczenie jest dostępne dla spraw zapisanych w Wienie, przed rozpoczęciem zatwierdzania podziału.");
            if (caseIds == null || caseIds.Length == 0 || caseIds.Any(id => id <= 0) || caseIds.Distinct().Count() != caseIds.Length)
                throw new InvalidOperationException("Zaznacz sprawy do wykluczenia; lista nie może zawierać pustych ani powtórzonych identyfikatorów.");
            if (import == null || import.SprawaDescriptor == null || import.SprawaDescriptor.Any(r => r == null))
                throw new InvalidOperationException("Brak prawidłowego zapisu źródłowego paczki.");

            // Only IDs come from the client. A merged case must have exactly one
            // original signature in the persisted batch. Stage no debtor data.
            var imported = import.SprawaDescriptor.Where(r => r.czy_ok && r.WienaCaseId > 0)
                .ToLookup(r => r.WienaCaseId, r => r.sygn_obciaz);
            var selection = new XElement("cases");
            foreach (int id in caseIds.OrderBy(value => value))
            {
                string signature = imported[id].FirstOrDefault();
                if (String.IsNullOrWhiteSpace(signature) || signature.Length > 16 || imported[id].Any(s => s != signature))
                    throw new InvalidOperationException("Wybrana sprawa nie należy do zapisanych spraw tej paczki albo ma nieprawidłową sygnaturę źródłową.");
                selection.Add(new XElement("c", new XAttribute("id", id), new XAttribute("s", signature)));
            }
            return selection.ToString(System.Xml.Linq.SaveOptions.DisableFormatting);
        }

        private static int ExecuteBillingExclusion(BillingImportBatch batch, string selection, int expectedCount,
            int? exclusionOfficeId, out bool commitStarted)
        {
            commitStarted = false;
            using (var wiena = new wiena_centralEntities())
            {
                var context = ((IObjectContextAdapter)wiena).ObjectContext;
                context.CommandTimeout = 120;
                var connection = (EntityConnection)context.Connection;
                connection.Open();
                context.ExecuteStoreCommand("SET XACT_ABORT ON; SET ANSI_NULLS ON; SET QUOTED_IDENTIFIER ON; SET ANSI_PADDING ON; SET ANSI_WARNINGS ON; SET CONCAT_NULL_YIELDS_NULL ON; SET ARITHABORT ON; SET NUMERIC_ROUNDABORT OFF;");
                using (var transaction = connection.BeginTransaction(IsolationLevel.Serializable))
                {
                    // Keep the dictionaries stable without locking sprawa while EF
                    // resolves the branch, default office and branch-specific symbol.
                    if (!wiena.firma.Any(f => f.ident == batch.BranchId && f.typ_firmy == batch.Firma && f.typ == 1 && f.aktywna == 1))
                        throw new InvalidOperationException("Oddział paczki w Wienie jest nieaktywny lub należy do innej firmy.");
                    if (exclusionOfficeId.HasValue)
                        ValidateBillingExclusionOffice(wiena.firma.SingleOrDefault(f => f.ident == exclusionOfficeId.Value));
                    symbol target = ResolveDistributionSymbol(wiena.symbol.Where(s => s.id_firmy == batch.BranchId).ToList(),
                        batch.BranchId, BillingDistributionExclusionSymbol);
                    if (target.ident <= 0) throw new InvalidOperationException("Nieprawidłowy symbol EZRM w oddziale paczki.");
                    BuildDistributionSignature(target.oznaczenie, 1, batch.Year);

                    var changed = new SqlParameter("@changed", SqlDbType.Int) { Direction = ParameterDirection.Output };
                    context.ExecuteStoreCommand(BillingExclusionUpdateSql,
                        new SqlParameter("@selection", SqlDbType.Xml) { Value = selection },
                        new SqlParameter("@expectedCount", expectedCount),
                        new SqlParameter("@branch", batch.BranchId), new SqlParameter("@source", batch.SymbolId),
                        new SqlParameter("@target", target.ident), new SqlParameter("@book", target.typ),
                        new SqlParameter("@designation", SqlDbType.VarChar, 10) { Value = target.oznaczenie.Trim() },
                        new SqlParameter("@year", SqlDbType.SmallInt) { Value = checked((short)batch.Year) },
                        new SqlParameter("@office", SqlDbType.Int) { Value = (object)exclusionOfficeId ?? DBNull.Value },
                        changed);
                    if (!(changed.Value is int) || (int)changed.Value < 0 || (int)changed.Value > expectedCount)
                        throw new InvalidOperationException("Nie potwierdzono liczby spraw wykluczonych w Wienie.");
                    commitStarted = true;
                    transaction.Commit();
                    return (int)changed.Value;
                }
            }
        }

        // One SQL request inside the existing Wiena transaction. The input XML is
        // unpacked before the first access to sprawa. No TVP type or unique index
        // is required. The exclusive lock also serializes us with approval.
        private const string BillingExclusionUpdateSql = @"
DECLARE @wanted TABLE (CaseId int PRIMARY KEY, Original nvarchar(16) NOT NULL);
INSERT @wanted (CaseId, Original)
SELECT c.value('@id', 'int'), c.value('@s', 'nvarchar(16)')
FROM @selection.nodes('/cases/c') AS x(c);
IF @@ROWCOUNT <> @expectedCount
BEGIN
    RAISERROR(N'Niepełna lista spraw do wykluczenia.', 16, 1);
    RETURN;
END;

-- Keep retries in the validation set, but allocate positions only within
-- the waiting-room partition. Compare signatures exactly, including case and spaces.
DECLARE @valid TABLE (CaseId int PRIMARY KEY, Seq int NULL, OfficeId int NULL);
INSERT @valid (CaseId, Seq, OfficeId)
SELECT s.ident, CASE WHEN s.id_symbol <> @target
                     THEN ROW_NUMBER() OVER (PARTITION BY s.id_symbol ORDER BY s.ident) END,
       COALESCE(@office, s.id_kancelarii)
FROM @wanted AS w
JOIN dbo.sprawa AS s WITH (TABLOCKX, HOLDLOCK) ON s.ident = w.CaseId
WHERE s.id_firmy = @branch AND s.czyus = 0
  AND (s.id_symbol = @target OR
       (s.id_symbol = @source AND s.rok = @year AND ISNULL(s.id_kancelarii, 0) <= 0
        AND CONVERT(varbinary(32), CONVERT(nvarchar(16), s.sygnatura)) = CONVERT(varbinary(32), w.Original)));
IF @@ROWCOUNT <> @expectedCount
BEGIN
    DECLARE @invalid nvarchar(16);
    SELECT TOP (1) @invalid = w.Original FROM @wanted AS w
    WHERE NOT EXISTS (SELECT 1 FROM @valid AS v WHERE v.CaseId = w.CaseId)
    ORDER BY w.CaseId;
    RAISERROR(N'Sprawa „%s” nie znajduje się już w poczekalni, ma kancelarię lub została usunięta. Odśwież paczkę.', 16, 1, @invalid);
    RETURN;
END;

SELECT @changed = COUNT(*) FROM @valid WHERE Seq IS NOT NULL;
IF @changed = 0 RETURN;

-- Include deleted rows and historical duplicates. Use bigint until we know
-- the last signature fits both poz and the 16-character Wiena column.
DECLARE @last bigint, @suffix varchar(5);
SELECT @last = ISNULL(MAX(poz), 0) FROM dbo.sprawa
WHERE id_firmy = @branch AND id_symbol = @target AND rok = @year;
IF @last < 0 SET @last = 0;
SET @suffix = '/' + CONVERT(varchar(4), @year);
IF @last + @changed > 2147483647 OR LEN(@designation + '-' + CONVERT(varchar(20), @last + @changed) + @suffix) > 16
BEGIN
    RAISERROR(N'Brak miejsca na kolejne sygnatury EZRM w limicie 16 znaków Wieny.', 16, 1);
    RETURN;
END;

UPDATE s
SET id_symbol = @target, ksiega = @book, poz = @last + v.Seq, rok = @year,
    sygnatura = @designation + '-' + CONVERT(varchar(20), @last + v.Seq) + @suffix,
    id_kancelarii = v.OfficeId, d_modyfikacji = GETDATE()
FROM dbo.sprawa AS s JOIN @valid AS v ON v.CaseId = s.ident
WHERE v.Seq IS NOT NULL;

-- A legacy trigger may change or skip part of a multi-row update. Verify
-- persisted assignments before committing, regardless of trigger row counts.
IF @@ROWCOUNT <> @changed OR EXISTS
(
    SELECT 1 FROM @valid AS v WHERE v.Seq IS NOT NULL AND NOT EXISTS
    (
        SELECT 1 FROM dbo.sprawa AS s WHERE s.ident = v.CaseId
          AND s.id_firmy = @branch AND s.czyus = 0 AND s.id_symbol = @target
          AND s.ksiega = @book AND s.rok = @year AND s.poz = @last + v.Seq
          AND (s.id_kancelarii = v.OfficeId OR (s.id_kancelarii IS NULL AND v.OfficeId IS NULL))
          AND CONVERT(varbinary(16), s.sygnatura) =
              CONVERT(varbinary(16), @designation + '-' + CONVERT(varchar(20), @last + v.Seq) + @suffix)
    )
)
BEGIN
    RAISERROR(N'Nie potwierdzono zapisu wszystkich sygnatur i kancelarii EZRM. Wycofano wykluczenie.', 16, 1);
    RETURN;
END;";

        private static string GetBillingImportBatchDisplayXml(BillingImportBatch batch)
        {
            if (batch.Status != "Completed" && batch.Status != "Partial") return batch.ImportXml;
            ImportSprawBilling import = ReadBatchXml(batch.ImportXml);
            int[] ids = import.SprawaDescriptor.Where(r => r.czy_ok && r.WienaCaseId > 0)
                .Select(r => r.WienaCaseId).Distinct().ToArray();
            var records = new List<sprawa>();
            var symbols = new List<symbol>();
            using (var wiena = new wiena_centralEntities())
            {
                wiena.Configuration.LazyLoadingEnabled = false;
                for (int offset = 0; offset < ids.Length; offset += 500)
                {
                    int[] chunk = ids.Skip(offset).Take(500).ToArray();
                    records.AddRange(wiena.sprawa.Where(s => chunk.Contains(s.ident)).ToList());
                }
                int[] symbolIds = records.Where(r => r.id_symbol.HasValue).Select(r => r.id_symbol.Value).Distinct().ToArray();
                for (int offset = 0; offset < symbolIds.Length; offset += 500)
                {
                    int[] chunk = symbolIds.Skip(offset).Take(500).ToArray();
                    symbols.AddRange(wiena.symbol.Where(s => chunk.Contains(s.ident)).ToList());
                }
            }
            ApplyBillingExclusionDisplay(import, batch, records, symbols);
            return WriteBatchXml(import);
        }

        private static void ApplyBillingExclusionDisplay(ImportSprawBilling import, BillingImportBatch batch,
            IEnumerable<sprawa> records, IEnumerable<symbol> symbols)
        {
            var byId = records.ToDictionary(r => r.ident);
            var excludedSymbols = new HashSet<int>(symbols.Where(s => String.Equals((s.oznaczenie ?? String.Empty).Trim(),
                BillingDistributionExclusionSymbol, StringComparison.OrdinalIgnoreCase)).Select(s => s.ident));
            bool editable = (batch.Status == "Completed" || batch.Status == "Partial") && batch.DistributionState == "Planning";
            foreach (SprImportDescriptor row in import.SprawaDescriptor)
            {
                row.SelectedForExclusion = false;
                row.ExcludedFromDistribution = false;
                row.CanExcludeFromDistribution = false;
                row.CurrentWienaSignature = String.Empty;
                sprawa record;
                if (!row.czy_ok || row.WienaCaseId <= 0 || !byId.TryGetValue(row.WienaCaseId, out record)) continue;
                row.CurrentWienaSignature = record.sygnatura ?? String.Empty;
                row.ExcludedFromDistribution = record.id_symbol.HasValue && excludedSymbols.Contains(record.id_symbol.Value);
                row.CanExcludeFromDistribution = editable && !row.ExcludedFromDistribution && record.czyus == 0 &&
                    record.id_firmy == batch.BranchId && record.id_symbol == batch.SymbolId && record.rok == batch.Year &&
                    record.sygnatura == row.sygn_obciaz && record.id_kancelarii.GetValueOrDefault() <= 0;
            }
        }
    }
}
