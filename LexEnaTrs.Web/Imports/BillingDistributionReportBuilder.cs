using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LexEnaTrs.Web.Models;

namespace LexEnaTrs.Web
{
    public partial class LexEnaMeritumDomainService
    {
        private static BillingDistributionReportData BuildBillingDistributionReportData(
            BillingImportBatch batch, BillingDistribution distribution, DateTime generatedAt, string login)
        {
            if (batch == null || distribution == null || batch.Id != distribution.BatchId ||
                distribution.Cases == null || distribution.Offices == null ||
                distribution.Cases.Any(c => c == null) || distribution.Offices.Any(o => o == null) ||
                (batch.DistributionState != "Planning" && batch.DistributionState != "Approved"))
                throw new InvalidOperationException("Nie można przygotować raportu dla bieżącego stanu paczki.");
            bool approved = batch.DistributionState == "Approved";
            if ((approved && (!distribution.HasSavedProposal || !distribution.ApprovedAt.HasValue)) ||
                (distribution.HasSavedProposal && distribution.ProposalId == Guid.Empty))
                throw new InvalidOperationException("Brak potwierdzonego wyniku podziału do raportu. Odśwież paczkę.");
            var cases = distribution.Cases.Where(c => c.WienaCaseId > 0).ToArray();
            if (cases.Select(c => c.WienaCaseId).Distinct().Count() != cases.Length ||
                distribution.Offices.Select(o => o.UnitId).Distinct().Count() != distribution.Offices.Length)
                throw new InvalidOperationException("Zapis podziału zawiera powtórzone sprawy lub kancelarie.");
            var officeMap = distribution.Offices.ToDictionary(o => o.UnitId);
            var rows = new List<BillingDistributionReportRow>();
            foreach (var item in cases)
            {
                var row = new BillingDistributionReportRow
                {
                    WienaCaseId = item.WienaCaseId, CaseCount = 1, Amount = item.Amount,
                    SignatureBeforeApproval = item.SignatureBeforeApproval ?? String.Empty,
                    DebtorName = item.DebtorName ?? String.Empty,
                    CustomerNumber = item.CustomerNumber ?? String.Empty
                };
                BillingDistributionOffice office;
                if (item.ExcludedFromDistribution)
                {
                    row.CategorySort = 1;
                    row.OfficeKey = "EZRM";
                    row.GroupName = "Sprawy wykluczone z podziału — EZRM";
                    // This signature has already been assigned in Wiena, even when
                    // no allocation proposal exists or the saved preview is obsolete.
                    row.Signature = item.Signature ?? String.Empty;
                    row.Note = String.Empty;
                }
                else if (distribution.HasSavedProposal && item.AssignedUnitId.HasValue &&
                    officeMap.TryGetValue(item.AssignedUnitId.Value, out office) && office.Selected &&
                    item.Eligible && (!approved || item.Decreed))
                {
                    row.CategorySort = 0;
                    row.OfficeKey = "OFFICE:" + office.UnitId.ToString(CultureInfo.InvariantCulture);
                    row.GroupName = DistributionReportOfficeName(office);
                    row.Signature = approved ? item.Signature ?? String.Empty : item.DecreeSignature ?? String.Empty;
                    row.Note = DistributionReportAssignmentNote(item);
                    if (!approved && !String.IsNullOrWhiteSpace(item.DecreeSignatureIssue))
                        row.Note = (row.Note + " " + item.DecreeSignatureIssue).Trim();
                }
                else
                {
                    row.CategorySort = 2;
                    row.OfficeKey = "OTHER";
                    row.GroupName = "Sprawy nieprzydzielone i pozostałe";
                    row.Signature = item.Signature ?? String.Empty;
                    row.Note = !String.IsNullOrWhiteSpace(item.ExclusionReason) ? item.ExclusionReason :
                        (!String.IsNullOrWhiteSpace(item.AssignmentBlockReason) ? item.AssignmentBlockReason :
                        "Nie przypisano kancelarii w zapisanym podziale.");
                }
                rows.Add(row);
            }
            foreach (var office in distribution.Offices.Where(o => o.Selected))
            {
                string key = "OFFICE:" + office.UnitId.ToString(CultureInfo.InvariantCulture);
                if (!rows.Any(r => r.OfficeKey == key))
                    rows.Add(EmptyDistributionReportRow(0, key, DistributionReportOfficeName(office), "Brak przypisanych spraw."));
            }
            if (!rows.Any(r => r.CategorySort == 1))
                rows.Add(EmptyDistributionReportRow(1, "EZRM", "Sprawy wykluczone z podziału — EZRM", "Brak spraw wykluczonych EZRM."));
            rows = rows.OrderBy(r => r.CategorySort).ThenBy(r => r.GroupName, StringComparer.Create(new CultureInfo("pl-PL"), true))
                .ThenBy(r => r.OfficeKey, StringComparer.Ordinal).ThenBy(r => r.WienaCaseId).ToList();
            foreach (var group in rows.GroupBy(r => r.OfficeKey))
            {
                int number = 0;
                foreach (var row in group) row.RowNumber = row.CaseCount == 0 ? 0 : ++number;
            }
            var import = ReadBatchXml(batch.ImportXml);
            var report = new BillingDistributionReportData
            {
                BatchName = batch.Name ?? String.Empty, SourceFileName = batch.SourceFileName ?? String.Empty,
                BranchName = import.Oddzial ?? ("Oddział ID " + batch.BranchId.ToString(CultureInfo.InvariantCulture)),
                StateLabel = approved ? "ZATWIERDZONY PODZIAŁ — ZADEKRETOWANO W WIENIE" :
                    (distribution.HasSavedProposal ? "PROPOZYCJA PODZIAŁU — NIEZATWIERDZONA" : "PRZED PODZIAŁEM — BRAK ZAPISANEJ PROPOZYCJI"),
                GeneratedAtText = generatedAt.ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture),
                GeneratedBy = login ?? String.Empty,
                ProposalDateText = distribution.HasSavedProposal && distribution.CalculatedAt != DateTime.MinValue
                    ? distribution.CalculatedAt.ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture) : "—",
                ApprovalDateText = approved ? distribution.ApprovedAt.Value.ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture) : "—",
                ApprovedBy = approved ? distribution.ApprovedBy ?? String.Empty : String.Empty,
                SignatureNote = approved
                    ? "Sygnatury kancelarii pochodzą z zatwierdzonej dekretacji; EZRM oznacza wykluczenie z podziału."
                    : "Sygnatury kancelarii są podglądem, bez rezerwacji numerów. Sygnatury EZRM i spraw nieprzydzielonych są już zapisane w Wienie.",
                Rows = rows.ToArray()
            };
            report.SignatureNote += " Kwoty należności pochodzą z XML paczki. Raport obejmuje sprawy zapisane w Wienie.";
            int notImported = distribution.Cases.Count(c => c.WienaCaseId <= 0);
            if (notImported > 0)
                report.SignatureNote += " Pozycje XML niezapisane w Wienie: " + notImported.ToString(CultureInfo.InvariantCulture) + ".";
            report.AssignedCount = rows.Where(r => r.CategorySort == 0).Sum(r => r.CaseCount);
            report.AssignedAmount = rows.Where(r => r.CategorySort == 0).Sum(r => r.Amount);
            report.ExcludedCount = rows.Where(r => r.CategorySort == 1).Sum(r => r.CaseCount);
            report.ExcludedAmount = rows.Where(r => r.CategorySort == 1).Sum(r => r.Amount);
            report.OtherCount = rows.Where(r => r.CategorySort == 2).Sum(r => r.CaseCount);
            report.OtherAmount = rows.Where(r => r.CategorySort == 2).Sum(r => r.Amount);
            report.TotalCount = rows.Sum(r => r.CaseCount);
            report.TotalAmount = rows.Sum(r => r.Amount);
            return report;
        }

        private static string DistributionReportAssignmentNote(BillingDistributionCase item)
        {
            if (item.ManualAssignment) return "Ręczna zmiana kancelarii.";
            if (!item.FixedUnitId.HasValue || item.AssignedUnitId != item.FixedUnitId)
                return String.Empty;

            string[] matchTypes = item.HistoryMatchTypes;
            if (matchTypes == null || matchTypes.Length == 0)
            {
                // Approved snapshots from before HistoryMatchTypes was introduced
                // retain the identifiers in this known prefix. Never infer a match
                // from an office name or from the remainder of the description.
                string reason = item.AssignmentReason ?? String.Empty;
                string prefix = new[] { "Dotychczasowa kancelaria — ", "Kancelaria powiązana — " }
                    .FirstOrDefault(p => reason.StartsWith(p, StringComparison.Ordinal));
                if (prefix != null)
                    matchTypes = reason.Substring(prefix.Length).Split('.')[0].Split(',');
            }
            string[] identifiers = (matchTypes ?? new string[0])
                .Select(t => (t ?? String.Empty).Trim())
                .Select(t => t == "nr ewidencyjny" ? "nr kontrahenta" : t)
                .Where(t => t == "NIP" || t == "PESEL" || t == "nr kontrahenta")
                .Distinct().OrderBy(t => t, StringComparer.Ordinal).ToArray();
            string basis = identifiers.Length > 0
                ? "zgodności " + String.Join(", ", identifiers) + " ze sprawą "
                : "historii dłużnika ze sprawy ";
            return "Przypisano na podstawie " + basis +
                (String.IsNullOrWhiteSpace(item.PreviousSignature)
                    ? "(brak zapisanej sygnatury)" : item.PreviousSignature.Trim()) + ".";
        }

        private static string DistributionReportOfficeName(BillingDistributionOffice office)
        {
            return (String.IsNullOrWhiteSpace(office.Name) ? "Kancelaria" : office.Name.Trim()) +
                " (ID Wiena " + office.WienaFirmaId.ToString(CultureInfo.InvariantCulture) + ")";
        }

        private static BillingDistributionReportRow EmptyDistributionReportRow(int category, string key, string name, string note)
        {
            return new BillingDistributionReportRow
            {
                CategorySort = category, OfficeKey = key, GroupName = name,
                Signature = String.Empty, SignatureBeforeApproval = String.Empty,
                DebtorName = String.Empty, CustomerNumber = String.Empty, Note = note
            };
        }
    }
}
