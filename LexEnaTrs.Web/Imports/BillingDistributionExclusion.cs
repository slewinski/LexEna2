using System;
using System.Collections.Generic;
using System.Data;
using System.Data.EntityClient;
using System.Data.Entity.Infrastructure;
using System.Data.Objects;
using System.Data.SqlClient;
using System.Linq;
using System.ServiceModel.DomainServices.Server;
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
                    int[] ids = ValidateBillingExclusionSelection(batch, import, caseIds);
                    int? exclusionOfficeId = ReadBillingExclusionOffice(batch.Firma);
                    ExecuteBillingExclusion(batch, import, ids, exclusionOfficeId, out wienaCommitStarted);

                    // The source XML retains the original registration signatures.
                    // EZRM is durable in Wiena itself; stale proposals are also checked
                    // against the live symbols by approval if this local commit fails.
                    int changed = ObjectContext.ExecuteStoreCommand(
                        "UPDATE dbo.BillingImportBatch SET DistributionXml = NULL, DistributionUpdatedAt = NULL " +
                        "WHERE Id = @id AND Firma = @firma AND DistributionState = N'Planning' AND Status IN (N'Completed', N'Partial')",
                        new SqlParameter("@id", batchId), new SqlParameter("@firma", firma));
                    if (changed != 1)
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

        private static int[] ValidateBillingExclusionSelection(BillingImportBatch batch,
            ImportSprawBilling import, int[] caseIds)
        {
            if (batch == null || (batch.Status != "Completed" && batch.Status != "Partial") || batch.DistributionState != "Planning")
                throw new InvalidOperationException("Wykluczenie jest dostępne dla spraw zapisanych w Wienie, przed rozpoczęciem zatwierdzania podziału.");
            if (caseIds == null || caseIds.Length == 0 || caseIds.Any(id => id <= 0) || caseIds.Distinct().Count() != caseIds.Length)
                throw new InvalidOperationException("Zaznacz sprawy do wykluczenia; lista nie może zawierać pustych ani powtórzonych identyfikatorów.");
            if (import == null || import.SprawaDescriptor == null || import.SprawaDescriptor.Any(r => r == null))
                throw new InvalidOperationException("Brak prawidłowego zapisu źródłowego paczki.");
            var imported = import.SprawaDescriptor.Where(r => r.czy_ok && r.WienaCaseId > 0)
                .GroupBy(r => r.WienaCaseId).ToDictionary(g => g.Key, g => g.ToArray());
            foreach (int id in caseIds)
            {
                SprImportDescriptor[] rows;
                if (!imported.TryGetValue(id, out rows) || rows.Any(r => String.IsNullOrWhiteSpace(r.sygn_obciaz)) ||
                    rows.Select(r => r.sygn_obciaz).Distinct().Count() != 1)
                    throw new InvalidOperationException("Wybrana sprawa nie należy do zapisanych spraw tej paczki albo ma nieprawidłową sygnaturę źródłową.");
            }
            return caseIds.OrderBy(id => id).ToArray();
        }

        private static void ExecuteBillingExclusion(BillingImportBatch batch, ImportSprawBilling import,
            int[] ids, int? exclusionOfficeId, out bool commitStarted)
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
                    // Historic duplicates are allowed. Hold the writer lock from
                    // before MAX(poz) through SaveChanges and commit, as in approval.
                    context.ExecuteStoreCommand("SELECT TOP (1) ident FROM dbo.sprawa WITH (TABLOCKX, HOLDLOCK)");
                    if (!wiena.firma.Any(f => f.ident == batch.BranchId && f.typ_firmy == batch.Firma && f.typ == 1 && f.aktywna == 1))
                        throw new InvalidOperationException("Oddział paczki w Wienie jest nieaktywny lub należy do innej firmy.");
                    if (exclusionOfficeId.HasValue)
                        ValidateBillingExclusionOffice(wiena.firma.SingleOrDefault(f => f.ident == exclusionOfficeId.Value));
                    symbol target = ResolveDistributionSymbol(wiena.symbol.Where(s => s.id_firmy == batch.BranchId).ToList(),
                        batch.BranchId, BillingDistributionExclusionSymbol);
                    var expected = import.SprawaDescriptor.Where(r => r.czy_ok && r.WienaCaseId > 0)
                        .GroupBy(r => r.WienaCaseId).ToDictionary(g => g.Key, g => g.First());
                    var actual = new Dictionary<int, sprawa>();
                    for (int offset = 0; offset < ids.Length; offset += 500)
                    {
                        int[] chunk = ids.Skip(offset).Take(500).ToArray();
                        foreach (sprawa record in wiena.sprawa.Where(s => chunk.Contains(s.ident)).ToList())
                            actual.Add(record.ident, record);
                    }
                    // Validate the whole selection before assigning any numbers.
                    foreach (int id in ids)
                    {
                        sprawa record;
                        actual.TryGetValue(id, out record);
                        ValidateBillingCaseForExclusion(record, batch, expected[id], target);
                    }
                    int lastNumber = QueryDistributionNumberingCases(wiena.sprawa, batch.BranchId, target.ident, batch.Year)
                        .Select(s => (int?)s.poz).Max().GetValueOrDefault();
                    DateTime modifiedAt = DateTime.Now;
                    foreach (int id in ids)
                        lastNumber = ApplyBillingCaseExclusion(actual[id], batch, expected[id], target, lastNumber, modifiedAt, exclusionOfficeId);
                    wiena.SaveChanges();
                    commitStarted = true;
                    transaction.Commit();
                }
            }
        }

        private static void ValidateBillingCaseForExclusion(sprawa record, BillingImportBatch batch,
            SprImportDescriptor expected, symbol target)
        {
            if (batch == null || expected == null || !expected.czy_ok || expected.WienaCaseId <= 0 ||
                target == null || target.ident <= 0 || target.id_firmy != batch.BranchId ||
                !String.Equals((target.oznaczenie ?? String.Empty).Trim(), BillingDistributionExclusionSymbol, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Nieprawidłowe dane sprawy lub symbol EZRM w oddziale paczki.");
            if (record == null || record.ident != expected.WienaCaseId || record.czyus != 0 || record.id_firmy != batch.BranchId)
                throw new InvalidOperationException("Sprawa „" + expected.sygn_obciaz + "” została usunięta, przeniesiona albo nie istnieje w oddziale paczki.");
            // A repeated request after a lost response must not consume another number.
            if (record.id_symbol == target.ident) return;
            if (record.id_symbol != batch.SymbolId || record.rok != batch.Year ||
                record.sygnatura != expected.sygn_obciaz || record.id_kancelarii.GetValueOrDefault() > 0)
                throw new InvalidOperationException("Sprawa „" + expected.sygn_obciaz + "” nie znajduje się już w poczekalni albo ma przypisaną kancelarię. Odśwież paczkę.");
        }

        private static int ApplyBillingCaseExclusion(sprawa record, BillingImportBatch batch,
            SprImportDescriptor expected, symbol target, int lastNumber, DateTime modifiedAt, int? exclusionOfficeId)
        {
            ValidateBillingCaseForExclusion(record, batch, expected, target);
            if (exclusionOfficeId.HasValue && exclusionOfficeId.Value <= 0)
                throw new InvalidOperationException("Nieprawidłowa domyślna kancelaria dla spraw EZRM. Popraw ustawienie w Jednostkach windykacji.");
            // A retry must retain both the committed signature and the office chosen
            // at exclusion time, even if the default has since changed.
            if (record.id_symbol == target.ident) return lastNumber;
            int number = checked(Math.Max(0, lastNumber) + 1);
            string signature = BuildDistributionSignature(target.oznaczenie, number, batch.Year);
            record.id_symbol = target.ident;
            record.ksiega = target.typ;
            record.poz = number;
            record.rok = checked((short)batch.Year);
            record.sygnatura = signature;
            if (exclusionOfficeId.HasValue) record.id_kancelarii = exclusionOfficeId.Value;
            record.d_modyfikacji = modifiedAt;
            return number;
        }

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
