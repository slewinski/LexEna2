using System;
using System.IO;
using System.Linq;
using System.Xml.Serialization;
using LexEnaTrs.Web;
using LexEnaTrs.Web.Models;

internal static partial class SmokeTests
{
    private static void RunBillingReportChecks()
    {
        Check("report separates office case lists and EZRM with exact numeric counts and amounts", BillingReportOfficeGroups);
        Check("report before allocation keeps waiting cases unassigned and displays actual EZRM", BillingReportBeforeAllocation);
        Check("approved report preserves final signatures, original registration and approval metadata", BillingReportApprovedSnapshot);
        Check("report uses the assigned parent or explicit manual office, never the historical related office", BillingReportManualAndRelatedOffice);
        Check("report history remarks identify the matching debtor keys and the earlier case signature", BillingReportHistoryRemarks);
        Check("report omits routine allocation and EZRM reasons without claiming history for manual or unassigned cases", BillingReportRemarksScope);
        Check("legacy approved report remarks recover only identifier tokens from the saved history reason", BillingReportLegacyHistoryRemarks);
        Check("report skips failed import rows and preserves input snapshots without recalculating", BillingReportImportScopeAndNoMutation);
        Check("empty offices and entire EZRM batches have zero-weight placeholders and exact totals", BillingReportEmptyAndExcluded);
        Check("production report XML has no byte encoding declaration and preserves Unicode, leading zeroes and decimals", BillingReportXmlRoundTrip);
        Check("report builder rejects ambiguous cases, offices and incomplete approval states", BillingReportBuilderGuards);
        Check("report preparation accepts only completed imports and the current saved revision", BillingReportRequestGuards);
        Check("report proposal validation rejects stale data and allows a batch containing only EZRM", BillingReportProposalGuards);
    }

    private static BillingDistribution BillingReportFixture()
    {
        var data = ApprovalFixture();
        data.Cases[0].SignatureBeforeApproval = "POCZ-1/2026";
        data.Cases[0].DecreeSignature = "KA-15/2026";
        data.Cases[0].DebtorName = "Żaneta Łącka & Syn";
        data.Cases[0].CustomerNumber = "0000123456";
        data.Cases[1].SignatureBeforeApproval = "POCZ-2/2026";
        data.Cases[1].DecreeSignature = "KB-29/2026";
        data.Cases[1].DebtorName = "Łódzkie Przedsiębiorstwo";
        data.Cases[1].CustomerNumber = "00009876";
        data.Cases[2].SignatureBeforeApproval = "POCZ-3/2026";
        data.Cases[2].Signature = "EZRM-9/2026";
        data.Cases[2].DecreeSignature = "STALE-3/2026";
        data.Cases[2].DebtorName = "Dłużnik wykluczony";
        data.Cases[2].CustomerNumber = "00000001";
        return data;
    }

    private static BillingImportBatch BillingReportBatch(BillingDistribution data)
    {
        var batch = ApprovalBatch(data);
        batch.Name = "Paczka Łódź & Żary";
        batch.SourceFileName = "należności.xml";
        batch.DistributionState = data.ApprovalState;
        return batch;
    }

    private static BillingDistributionReportData BuildBillingReport(BillingImportBatch batch, BillingDistribution data)
    {
        return (BillingDistributionReportData)Call("BuildBillingDistributionReportData", batch, data,
            new DateTime(2026, 11, 17, 9, 8, 7), "Użytkownik Żółć");
    }

    private static void BillingReportOfficeGroups()
    {
        var data = BillingReportFixture();
        var report = BuildBillingReport(BillingReportBatch(data), data);
        Assert(report.StateLabel.Contains("PROPOZYCJA") && report.StateLabel.Contains("NIEZATWIERDZONA"),
            "A proposal was presented as a completed decree.");
        Equal(3, report.Rows.Length, "Report duplicated case rows.");
        Equal(2, report.AssignedCount, "Office total case count is incorrect.");
        Equal(201m, report.AssignedAmount, "Office totals changed decimal amounts.");
        Equal(1, report.ExcludedCount, "EZRM case was not counted separately.");
        Equal(50m, report.ExcludedAmount, "EZRM amount was lost or included twice.");
        Equal(3, report.TotalCount, "Grand total counts cases incorrectly.");
        Equal(251m, report.TotalAmount, "Grand total amount is incorrect.");
        Equal(0, report.OtherCount, "Assigned or excluded cases leaked into unassigned totals.");
        var first = report.Rows.Single(r => r.WienaCaseId == 701);
        Equal("OFFICE:10", first.OfficeKey, "Assigned case was grouped under a wrong office.");
        Equal("KA-15/2026", first.Signature, "Proposal report did not show its preview signature.");
        Equal("POCZ-1/2026", first.SignatureBeforeApproval, "Report lost the original waiting-room signature.");
        Assert(first.GroupName.Contains("Kancelaria A") && first.GroupName.Contains("9015"), "Office group label omitted its office identity.");
        var excluded = report.Rows.Single(r => r.WienaCaseId == 703);
        Equal("EZRM", excluded.OfficeKey, "Excluded case was grouped under an office.");
        Equal("EZRM-9/2026", excluded.Signature, "Excluded case used a stale proposed signature instead of current Wiena.");
        Equal("POCZ-3/2026", excluded.SignatureBeforeApproval, "EZRM row lost its registration signature.");
        Assert(report.Rows.All(r => r.CaseCount == 1 && r.RowNumber == 1), "Case numbering did not restart for each group.");
    }

    private static void BillingReportBeforeAllocation()
    {
        var data = BillingReportFixture();
        data.HasSavedProposal = false;
        data.ProposalId = Guid.Empty;
        data.CalculatedAt = DateTime.MinValue;
        // Even obsolete assignment metadata must not turn a draft into a division.
        var report = BuildBillingReport(BillingReportBatch(data), data);
        Assert(report.StateLabel.Contains("PRZED PODZIAŁEM"), "Unallocated report state is misleading.");
        Equal(0, report.AssignedCount, "Reading an unallocated report assigned cases.");
        Equal(2, report.OtherCount, "Waiting cases disappeared from a report without a proposal.");
        Equal(201m, report.OtherAmount, "Waiting amounts were not included exactly once.");
        Equal(1, report.ExcludedCount, "EZRM was lost before the first proposal.");
        Equal("POC-1/2026", report.Rows.Single(r => r.WienaCaseId == 701).Signature, "An unassigned case displayed an unreserved proposed number.");
        Equal("EZRM-9/2026", report.Rows.Single(r => r.WienaCaseId == 703).Signature, "Pre-allocation report lost EZRM.");
        Equal("—", report.ProposalDateText, "Unallocated report invented a proposal timestamp.");
        Equal(251m, report.TotalAmount, "Office placeholders inflated the total.");
    }

    private static void BillingReportApprovedSnapshot()
    {
        var data = BillingReportFixture();
        data.ApprovalState = "Approved";
        data.ApprovedAt = new DateTime(2026, 11, 16, 14, 15, 16);
        data.ApprovedBy = "Zatwierdzający Łukasz";
        data.Cases[0].Decreed = true;
        data.Cases[0].Signature = "KA-17/2026";
        data.Cases[1].Decreed = true;
        data.Cases[1].Signature = "KB-31/2026";
        var report = BuildBillingReport(BillingReportBatch(data), data);
        Assert(report.StateLabel.Contains("ZATWIERDZONY") && !report.StateLabel.Contains("NIEZATWIERDZONA"), "Approved report retained a proposal label.");
        Equal("KA-17/2026", report.Rows.Single(r => r.WienaCaseId == 701).Signature, "Final decree signature was replaced by the earlier preview.");
        Equal("KB-31/2026", report.Rows.Single(r => r.WienaCaseId == 702).Signature, "Second final signature was not retained.");
        Equal("POCZ-1/2026", report.Rows.Single(r => r.WienaCaseId == 701).SignatureBeforeApproval, "Approved report lost original registration.");
        Equal("16.11.2026 14:15:16", report.ApprovalDateText, "Approval timestamp changed.");
        Equal("Zatwierdzający Łukasz", report.ApprovedBy, "Approving user changed.");
        Equal("17.11.2026 09:08:07", report.GeneratedAtText, "Report creation timestamp changed.");
        Equal("08.11.2026 10:30:00", report.ProposalDateText, "Proposal timestamp disappeared after approval.");
        Equal("Użytkownik Żółć", report.GeneratedBy, "Report author was replaced by the approver.");
    }

    private static void BillingReportManualAndRelatedOffice()
    {
        var data = BillingReportFixture();
        data.Offices[0].RelatedWienaFirmaIds = new[] { 9900 };
        data.Cases[0].PreviousWienaFirmaId = 9900;
        data.Cases[0].PreviousOfficeName = "Kancelaria historyczna";
        data.Cases[0].HistoryMatchTypes = new[] { "PESEL" };
        data.Cases[0].AssignmentReason = "Kancelaria powiązana — PESEL. Przydział do kancelarii nadrzędnej.";
        var automatic = BuildBillingReport(BillingReportBatch(data), data);
        Equal("OFFICE:10", automatic.Rows.Single(r => r.WienaCaseId == 701).OfficeKey, "Related historical office became an allocation destination.");
        var automaticNote = automatic.Rows.Single(r => r.WienaCaseId == 701).Note;
        Assert(automaticNote.Contains("PESEL") && automaticNote.Contains(data.Cases[0].PreviousSignature),
            "Assignment through a related office lost the matching identifier or previous case signature.");
        Assert(!automatic.Rows.Any(r => r.OfficeKey.Contains("9900")), "Report added a related office as another participant.");
        ChangeManualOffice(data, 701, 20);
        var manual = BuildBillingReport(BillingReportBatch(data), data);
        var moved = manual.Rows.Single(r => r.WienaCaseId == 701);
        Equal("OFFICE:20", moved.OfficeKey, "Report ignored the explicit manual override.");
        Assert(moved.Note.Contains("Ręczna"), "Manual assignment was not identified.");
        Assert(!moved.Note.Contains("PESEL") && !moved.Note.Contains(data.Cases[0].PreviousSignature),
            "A manual override was incorrectly described as an automatic history assignment.");
        var officeRows = manual.Rows.Where(r => r.OfficeKey == "OFFICE:20").ToArray();
        Equal(2, officeRows.Sum(r => r.CaseCount), "Manual office count is incorrect.");
        Equal(201m, officeRows.Sum(r => r.Amount), "Manual office amount is incorrect.");
        Assert(officeRows.Select(r => r.RowNumber).SequenceEqual(new[] { 1, 2 }), "Office rows were not numbered consecutively.");
        var empty = manual.Rows.Single(r => r.OfficeKey == "OFFICE:10");
        Assert(empty.CaseCount == 0 && empty.Amount == 0m && empty.RowNumber == 0, "Empty parent contributed a fictitious case.");
    }

    private static void BillingReportHistoryRemarks()
    {
        var matches = new[]
        {
            new[] { "PESEL" }, new[] { "NIP" }, new[] { "nr ewidencyjny" },
            new[] { "PESEL", "NIP", "nr ewidencyjny" }
        };
        foreach (var match in matches)
        {
            var data = BillingReportFixture();
            data.Cases[0].HistoryMatchTypes = match;
            data.Cases[0].PreviousSignature = "HIST-42/2025";
            // Structured history metadata must take precedence over old UI text.
            data.Cases[0].AssignmentReason = "Dotychczasowa kancelaria — PESEL, NIP, nr ewidencyjny. Komunikat techniczny.";
            data = CopyDistribution(data);
            Assert(data.Cases[0].HistoryMatchTypes.SequenceEqual(match), "Saved proposal lost the structured history match types.");
            var row = BuildBillingReport(BillingReportBatch(data), data).Rows.Single(r => r.WienaCaseId == 701);
            Assert(row.Note.Contains("HIST-42/2025"), "History remark omitted the actual previous case signature.");
            Assert(!row.Note.Contains("POCZ-1/2026") && !row.Note.Contains("KA-15/2026"),
                "History remark substituted the new case's registration or proposed signature.");
            Equal(match.Contains("PESEL"), row.Note.Contains("PESEL"), "PESEL history remark does not reflect the matched key.");
            Equal(match.Contains("NIP"), row.Note.Contains("NIP"), "NIP history remark does not reflect the matched key.");
            Equal(match.Contains("nr ewidencyjny"), row.Note.Contains("nr kontrahenta"), "Customer number match was not described as nr kontrahenta.");
            Assert(!row.Note.Contains("Komunikat techniczny") && !row.Note.Contains("Dotychczasowa kancelaria —"),
                "Report copied the old UI assignment reason verbatim.");
        }
    }

    private static void BillingReportRemarksScope()
    {
        var data = BillingReportFixture();
        data.Cases[0].FixedUnitId = null;
        data.Cases[0].PreviousWienaFirmaId = 9900;
        data.Cases[0].HistoryMatchTypes = new[] { "PESEL" };
        data.Cases[0].AssignmentReason = "Dotychczasowa kancelaria — PESEL. Dotychczasowa kancelaria nie uczestniczy w przydziale; sprawa podlega zwykłemu podziałowi.";
        var excluded = data.Cases[2];
        excluded.HistoryMatchTypes = new[] { "PESEL" };
        excluded.FixedUnitId = excluded.AssignedUnitId = 10;
        excluded.PreviousSignature = "KA-99/2025";
        excluded.AssignmentReason = "Wykluczono z dalszego podziału (EZRM).";
        var report = BuildBillingReport(BillingReportBatch(data), data);
        Equal(String.Empty, report.Rows.Single(r => r.WienaCaseId == 701).Note,
            "History in a nonparticipating office leaked into the ordinary allocation remarks.");
        Equal(String.Empty, report.Rows.Single(r => r.WienaCaseId == 702).Note, "Ordinary allocation acquired a misleading history remark.");
        Equal(String.Empty, report.Rows.Single(r => r.WienaCaseId == 703).Note, "EZRM report row retained a redundant exclusion or historical assignment message.");

        data = BillingReportFixture();
        data.Cases[0].HistoryMatchTypes = new[] { "PESEL" };
        data.Cases[0].ManualAssignment = true;
        report = BuildBillingReport(BillingReportBatch(data), data);
        string manualNote = report.Rows.Single(r => r.WienaCaseId == 701).Note;
        Assert(manualNote.Contains("Ręczna") && !manualNote.Contains("PESEL") && !manualNote.Contains(data.Cases[0].PreviousSignature),
            "A manual decision matching the historical office was incorrectly attributed to automatic history matching.");

        data.Cases[0].ManualAssignment = false;
        data.Cases[0].AssignedUnitId = 20;
        report = BuildBillingReport(BillingReportBatch(data), data);
        Equal(String.Empty, report.Rows.Single(r => r.WienaCaseId == 701).Note,
            "A case assigned away from its historical office still claimed a historical assignment.");
        data.HasSavedProposal = false;
        data.ProposalId = Guid.Empty;
        report = BuildBillingReport(BillingReportBatch(data), data);
        Assert(!report.Rows.Single(r => r.WienaCaseId == 701).Note.Contains(data.Cases[0].PreviousSignature),
            "An unallocated case claimed an assignment from history.");
    }

    private static void BillingReportLegacyHistoryRemarks()
    {
        foreach (string prefix in new[] { "Dotychczasowa kancelaria — ", "Kancelaria powiązana — " })
        {
            var data = BillingReportFixture();
            data.ApprovalState = "Approved";
            data.ApprovedAt = new DateTime(2026, 11, 16, 14, 15, 16);
            data.ApprovedBy = "Zatwierdzający Łukasz";
            data.Cases[0].Decreed = data.Cases[1].Decreed = true;
            data.Cases[0].Signature = "KA-17/2026";
            data.Cases[0].HistoryMatchTypes = null;
            data.Cases[0].AssignmentReason = prefix + "NIP, nr ewidencyjny. Przydział do kancelarii nadrzędnej: Kancelaria PESEL.";
            Assert(!SerializeDistribution(data).Contains("HistoryMatchTypes"), "Legacy fixture unexpectedly contains the new history metadata.");
            data = CopyDistribution(data);
            var row = BuildBillingReport(BillingReportBatch(data), data).Rows.Single(r => r.WienaCaseId == 701);
            Assert(row.Note.Contains("NIP") && row.Note.Contains("nr kontrahenta") && row.Note.Contains("KA-5/2025"),
                "Legacy approved snapshot lost its match identifiers or earlier case signature.");
            Assert(!row.Note.Contains("PESEL") && !row.Note.Contains("kancelarii nadrzędnej"),
                "Legacy parser treated the office name or trailing explanation as a matched identifier.");
            Equal("KA-17/2026", row.Signature, "Legacy remark generation changed the final decreed signature.");
        }
    }

    private static void BillingReportImportScopeAndNoMutation()
    {
        var data = BillingReportFixture();
        data.Cases = data.Cases.Concat(new[] { new BillingDistributionCase
        {
            BatchRowNumber = 4, WienaCaseId = 0, Amount = 999.99m, DebtorName = "Nie zaimportowano",
            Eligible = false, ExclusionReason = "Błąd importu"
        } }).ToArray();
        var batch = BillingReportBatch(data);
        string before = SerializeDistribution(data), importBefore = batch.ImportXml, proposalBefore = batch.DistributionXml;
        var report = BuildBillingReport(batch, data);
        Assert(!report.Rows.Any(r => r.DebtorName == "Nie zaimportowano"), "A failed XML row was reported as a Wiena case.");
        Assert(report.SignatureNote.Contains("Pozycje XML niezapisane w Wienie: 1"), "Report hid the omitted import row count.");
        Equal(3, report.TotalCount, "Unimported row inflated case counts.");
        Equal(251m, report.TotalAmount, "Unimported amount inflated report totals.");
        Equal(before, SerializeDistribution(data), "Report building recalculated or changed assignments.");
        Equal(importBefore, batch.ImportXml, "Report building changed source XML.");
        Equal(proposalBefore, batch.DistributionXml, "Report building changed the saved proposal.");
        Equal("Paczka Łódź & Żary", report.BatchName, "Report omitted the package name.");
        Equal("należności.xml", report.SourceFileName, "Report omitted the source filename.");
        Equal("Łódź & Żary", report.BranchName, "Report omitted the imported branch name.");
    }

    private static void BillingReportEmptyAndExcluded()
    {
        var data = BillingReportFixture();
        data.Cases = data.Cases.Where(c => c.ExcludedFromDistribution).ToArray();
        var excluded = BuildBillingReport(BillingReportBatch(data), data);
        Equal(0, excluded.AssignedCount, "Entirely excluded batch gained office cases.");
        Equal(1, excluded.ExcludedCount, "Entirely excluded batch lost its case.");
        Equal(50m, excluded.TotalAmount, "Empty office placeholders inflated an excluded batch.");
        Assert(excluded.Rows.Where(r => r.CategorySort == 0).All(r => r.WienaCaseId == 0 && r.CaseCount == 0 && r.Amount == 0m),
            "A selected office without cases has a nonempty placeholder.");
        data.Cases = new BillingDistributionCase[0];
        data.Offices = new BillingDistributionOffice[0];
        data.HasSavedProposal = false;
        data.ProposalId = Guid.Empty;
        var emptyBatch = BillingReportBatch(data);
        // A report can have no current case rows, but its source batch still has
        // the original import document used for branch/package identification.
        emptyBatch.ImportXml = Write(Fixture());
        var empty = BuildBillingReport(emptyBatch, data);
        Equal(0, empty.TotalCount, "Empty report invented a case.");
        Equal(0m, empty.TotalAmount, "Empty report invented an amount.");
        Assert(empty.Rows.Length == 1 && empty.Rows[0].OfficeKey == "EZRM" && empty.Rows[0].CaseCount == 0,
            "Empty report lacks its explicit no-EZRM summary.");
    }

    private static void BillingReportXmlRoundTrip()
    {
        var data = BillingReportFixture();
        data.Cases[0].Amount = 1234567890123.45m;
        data.Cases[0].DebtorName = "Żaneta Łącka & Syn — 東京 \U0001F642";
        var report = BuildBillingReport(BillingReportBatch(data), data);
        string note = "Tekst zawiera deklarację <?xml version=\"1.0\" encoding=\"utf-8\"?> jako dane.";
        report.Rows.Single(r => r.WienaCaseId == 701).Note = note;
        var serializer = new XmlSerializer(typeof(BillingDistributionReportData));
        string xml = (string)Call("SerializeBillingDistributionReportData", report);
        Assert(xml.StartsWith("<BillingDistributionReportData", StringComparison.Ordinal),
            "The production serializer emits a declaration or BOM incompatible with the NVARCHAR XML boundary.");
        BillingDistributionReportData restored;
        using (var reader = new StringReader(xml)) restored = (BillingDistributionReportData)serializer.Deserialize(reader);
        var row = restored.Rows.Single(r => r.WienaCaseId == 701);
        Equal("0000123456", row.CustomerNumber, "Report XML stripped leading zeroes.");
        Equal(data.Cases[0].DebtorName, row.DebtorName, "Report XML lost Unicode or escaped characters.");
        Equal(note, row.Note, "Report serialization changed an encoding declaration embedded in text data.");
        Equal(1234567890123.45m, row.Amount, "Report XML rounded a numeric amount.");
        Equal(report.TotalAmount, restored.TotalAmount, "Report XML changed the exact grand total.");
        Equal(report.BatchName, restored.BatchName, "Report XML altered package identification.");
    }

    private static void BillingReportBuilderGuards()
    {
        var data = BillingReportFixture();
        var batch = BillingReportBatch(data);
        var duplicate = CopyDistribution(data);
        duplicate.Cases = duplicate.Cases.Concat(new[] { duplicate.Cases[0] }).ToArray();
        Reject(delegate { BuildBillingReport(batch, duplicate); }, "Duplicate Wiena cases silently doubled report totals.");
        duplicate = CopyDistribution(data);
        duplicate.Offices = duplicate.Offices.Concat(new[] { duplicate.Offices[0] }).ToArray();
        Reject(delegate { BuildBillingReport(batch, duplicate); }, "Ambiguous office identities were accepted in a report.");
        batch.DistributionState = "Processing";
        Reject(delegate { BuildBillingReport(batch, data); }, "An incomplete decree was labelled as a reportable result.");
        batch.DistributionState = "Approved";
        Reject(delegate { BuildBillingReport(batch, data); }, "Approved report was generated without an approval timestamp.");
        batch.DistributionState = "Planning";
        data.ProposalId = Guid.Empty;
        Reject(delegate { BuildBillingReport(batch, data); }, "Saved report with no proposal identity was accepted.");
        data = BillingReportFixture();
        batch.Id = Guid.NewGuid();
        Reject(delegate { BuildBillingReport(batch, data); }, "Report combined two different batches.");
    }

    private static void BillingReportRequestGuards()
    {
        var data = BillingReportFixture();
        var batch = BillingReportBatch(data);
        string xmlBefore = batch.DistributionXml;
        var saved = (BillingDistribution)Call("ValidateBillingDistributionReportRequest", batch, data.ProposalId);
        Equal(data.ProposalId, saved.ProposalId, "Report read a different revision.");
        Equal(xmlBefore, batch.DistributionXml, "Report validation altered the saved proposal.");
        Reject(delegate { Call("ValidateBillingDistributionReportRequest", batch, Guid.NewGuid()); }, "A stale proposal ID was accepted.");
        Reject(delegate { Call("ValidateBillingDistributionReportRequest", batch, Guid.Empty); }, "A missing client revision bypassed the current proposal.");
        foreach (string state in new[] { "Processing", "Invalid", String.Empty })
        {
            batch.DistributionState = state;
            Reject(delegate { Call("ValidateBillingDistributionReportRequest", batch, data.ProposalId); }, "An invalid or uncertain decree state was accepted.");
        }
        batch.DistributionState = "Planning";
        foreach (string status in new[] { "Draft", "Processing", "ReviewRequired", String.Empty })
        {
            batch.Status = status;
            Reject(delegate { Call("ValidateBillingDistributionReportRequest", batch, data.ProposalId); }, "An unfinished import became reportable.");
        }
        batch.Status = "Partial";
        batch.DistributionXml = null;
        Assert(Call("ValidateBillingDistributionReportRequest", batch, Guid.Empty) == null, "A completed partial import could not be reported before allocation.");
        Reject(delegate { Call("ValidateBillingDistributionReportRequest", batch, data.ProposalId); }, "A deleted proposal was accepted using an old client revision.");
        batch.DistributionState = "Approved";
        Reject(delegate { Call("ValidateBillingDistributionReportRequest", batch, Guid.Empty); }, "Approved report was allowed without its saved result.");
    }

    private static void BillingReportProposalGuards()
    {
        var data = BillingReportFixture();
        var current = CopyDistribution(data);
        Call("ValidateBillingDistributionReportProposal", data, current);
        current.Cases[0].Amount += 0.01m;
        Reject(delegate { Call("ValidateBillingDistributionReportProposal", data, current); }, "A report silently accepted changed case amounts.");
        current = CopyDistribution(data);
        current.Cases[0].ExcludedFromDistribution = true;
        current.Cases[0].Eligible = false;
        Reject(delegate { Call("ValidateBillingDistributionReportProposal", data, current); }, "New exclusion silently changed a saved office report.");
        data.Cases = data.Cases.Where(c => c.ExcludedFromDistribution).ToArray();
        current = CopyDistribution(data);
        Call("ValidateBillingDistributionReportProposal", data, current);
        current.Cases[0].Eligible = true;
        current.Cases[0].ExcludedFromDistribution = false;
        Reject(delegate { Call("ValidateBillingDistributionReportProposal", data, current); }, "A new distributable case bypassed the entirely excluded report check.");
    }
}
