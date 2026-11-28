namespace LexEnaReporting.BillingDistribution
{
    using System;
    using System.Drawing;
    using System.Globalization;
    using Telerik.Reporting;
    using Telerik.Reporting.Drawing;

    partial class BillingDistributionReport
    {
        private SqlDataSource reportData;
        private ReportHeaderSection reportHeader;
        private GroupHeaderSection officeHeader;
        private DetailSection detail;
        private GroupFooterSection officeFooter;
        private ReportFooterSection reportFooter;
        private PageFooterSection pageFooter;

        private void InitializeComponent()
        {
            ((System.ComponentModel.ISupportInitialize)this).BeginInit();
            reportData = new SqlDataSource();
            reportData.Name = "billingDistributionData";
            reportData.ConnectionString = "LexEnaReporting.Properties.Settings.LexEnaPro";
            reportData.CommandTimeout = 120;
            reportData.Parameters.Add(new SqlDataSourceParameter("@ReportId", System.Data.DbType.Guid, "=Parameters.ReportId.Value"));
            reportData.SelectCommand = SnapshotQuery;

            reportHeader = new ReportHeaderSection { Name = "reportHeader", Height = Unit.Cm(5.8), KeepTogether = true };
            AddText(reportHeader, "title", 0, 0, 27.5, .65, "Podział paczki na kancelarie", true, 16);
            AddText(reportHeader, "batch", 0, .7, 27.5, .5, "=\"Paczka: \" + First(Fields.BatchName)", true, 12);
            AddText(reportHeader, "state", 0, 1.25, 27.5, .45, "=First(Fields.StateLabel)", true, 10);
            AddText(reportHeader, "branch", 0, 1.75, 27.5, .4,
                "=\"Oddział: \" + First(Fields.BranchName) + \"   |   Plik: \" + First(Fields.SourceFileName)", false, 9);
            AddText(reportHeader, "generated", 0, 2.2, 27.5, .4,
                "=\"Wygenerowano: \" + First(Fields.GeneratedAtText) + \"   |   Użytkownik: \" + First(Fields.GeneratedBy)", false, 9);
            AddText(reportHeader, "dates", 0, 2.65, 27.5, .4,
                "=\"Propozycja: \" + First(Fields.ProposalDateText) + \"   |   Zatwierdzenie: \" + First(Fields.ApprovalDateText) + \" \" + First(Fields.ApprovedBy)", false, 9);
            AddText(reportHeader, "signatureNote", 0, 3.1, 27.5, .45, "=First(Fields.SignatureNote)", false, 9);
            AddSummaryRow(reportHeader, "summaryCaption", 3.65, "Zestawienie", "Liczba spraw", "Kwota (zł)", true, false);
            AddSummaryRow(reportHeader, "assignedSummary", 4.05, "Przydzielone kancelariom", "=First(Fields.AssignedCount)", "=First(Fields.AssignedAmount)", false, true);
            AddSummaryRow(reportHeader, "excludedSummary", 4.45, "Wykluczone — EZRM", "=First(Fields.ExcludedCount)", "=First(Fields.ExcludedAmount)", false, true);
            AddSummaryRow(reportHeader, "otherSummary", 4.85, "Pozostałe / nieprzydzielone", "=First(Fields.OtherCount)", "=First(Fields.OtherAmount)", false, true);
            AddSummaryRow(reportHeader, "totalSummary", 5.25, "Razem w raporcie", "=First(Fields.TotalCount)", "=First(Fields.TotalAmount)", true, true);

            officeHeader = new GroupHeaderSection { Name = "officeHeader", Height = Unit.Cm(1.45), PrintOnEveryPage = true };
            TextBox groupTitle = AddText(officeHeader, "officeTitle", 0, .15, 27.5, .6, "=Fields.GroupName", true, 11);
            groupTitle.Style.BackgroundColor = Color.FromArgb(228, 235, 243);
            groupTitle.Style.Color = Color.FromArgb(30, 52, 77);
            AddColumns(officeHeader, .8, true);

            detail = new DetailSection { Name = "detail", Height = Unit.Cm(.58), CanShrink = true, KeepTogether = true };
            AddColumns(detail, 0, false);

            officeFooter = new GroupFooterSection { Name = "officeFooter", Height = Unit.Cm(.65), KeepTogether = true };
            AddSummaryRow(officeFooter, "officeTotal", 0, "Razem w zestawieniu", "=Sum(Fields.CaseCount)", "=Sum(Fields.Amount)", true, true);
            Group officeGroup = new Group { Name = "officeGroup", GroupHeader = officeHeader, GroupFooter = officeFooter, GroupKeepTogether = GroupKeepTogether.All };
            officeGroup.Groupings.Add(new Grouping("=Fields.OfficeKey"));
            officeGroup.Sortings.Add(new Sorting("=Fields.CategorySort", SortDirection.Asc));
            officeGroup.Sortings.Add(new Sorting("=Fields.GroupName", SortDirection.Asc));
            officeGroup.Sortings.Add(new Sorting("=Fields.OfficeKey", SortDirection.Asc));
            Groups.Add(officeGroup);

            reportFooter = new ReportFooterSection { Name = "reportFooter", Height = Unit.Cm(.8), KeepTogether = true };
            AddSummaryRow(reportFooter, "allCasesTotal", .1, "Łącznie wszystkie zestawienia", "=Sum(Fields.CaseCount)", "=Sum(Fields.Amount)", true, true);
            pageFooter = new PageFooterSection { Name = "pageFooter", Height = Unit.Cm(.5) };
            TextBox page = AddText(pageFooter, "pageNumber", 0, .1, 27.5, .3,
                "=\"Podział paczki   •   Strona \" + PageNumber + \" z \" + PageCount", false, 8);
            page.Style.TextAlign = HorizontalAlign.Right;

            Items.AddRange(new ReportItemBase[] { reportHeader, officeHeader, detail, officeFooter, reportFooter, pageFooter });
            DataSource = reportData;
            Sortings.Add(new Sorting("=Fields.RowNumber", SortDirection.Asc));
            Name = "BillingDistributionReport";
            DocumentName = "Podzial_paczki";
            Culture = new CultureInfo("pl-PL");
            Width = Unit.Cm(27.5);
            PageSettings.PaperKind = System.Drawing.Printing.PaperKind.A4;
            PageSettings.Landscape = true;
            PageSettings.Margins = new MarginsU(Unit.Mm(10), Unit.Mm(10), Unit.Mm(10), Unit.Mm(10));
            Style.Font.Name = "Arial";
            Style.Font.Size = Unit.Point(9);
            Style.BackgroundColor = Color.White;
            ReportParameters.Add(new ReportParameter
            {
                Name = "ReportId", Text = "Id raportu", Type = ReportParameterType.String,
                Visible = false, AllowNull = false, AllowBlank = false
            });
            ((System.ComponentModel.ISupportInitialize)this).EndInit();
        }

        private static void AddColumns(ReportSection section, double top, bool captions)
        {
            double[] widths = { .8, 3, 3, 6, 3.2, 3, 8.5 };
            string[] headers = { "Lp.", "Sygnatura Wiena / docelowa", "Sygnatura poczekalni", "Dłużnik", "Nr kontrahenta", "Kwota (zł)", "Uwagi" };
            string[] values = { "=IIf(Fields.CaseCount = 0, \"\", Fields.RowNumber)", "=Fields.Signature", "=Fields.SignatureBeforeApproval",
                "=Fields.DebtorName", "=Fields.CustomerNumber", "=Fields.Amount", "=Fields.Note" };
            double left = 0;
            for (int i = 0; i < widths.Length; i++)
            {
                TextBox box = AddText(section, (captions ? "caption" : "value") + i, left, top, widths[i], .58,
                    captions ? headers[i] : values[i], captions, captions ? 9 : 8.5);
                box.Style.BorderStyle.Default = BorderType.Solid;
                box.Style.BorderColor.Default = Color.FromArgb(205, 214, 224);
                box.Style.BorderWidth.Default = Unit.Point(.5);
                if (captions) box.Style.BackgroundColor = Color.FromArgb(244, 246, 249);
                else box.Anchoring = AnchoringStyles.Top | AnchoringStyles.Bottom;
                if (i == 0 || captions) box.Style.TextAlign = HorizontalAlign.Center;
                if (i == 5)
                {
                    box.Style.TextAlign = HorizontalAlign.Right;
                    if (!captions) box.Format = "{0:N2}";
                }
                left += widths[i];
            }
        }

        private static void AddSummaryRow(ReportSection section, string name, double top,
            string label, string count, string amount, bool bold, bool numeric)
        {
            TextBox caption = AddText(section, name + "Label", 0, top, 12.8, .4, label, bold, 9);
            TextBox totalCount = AddText(section, name + "Count", 12.8, top, 3.2, .4, count, bold, 9);
            TextBox totalAmount = AddText(section, name + "Amount", 16, top, 3, .4, amount, bold, 9);
            totalCount.Style.TextAlign = HorizontalAlign.Right;
            totalAmount.Style.TextAlign = HorizontalAlign.Right;
            if (numeric) { totalCount.Format = "{0:N0}"; totalAmount.Format = "{0:N2}"; }
            if (bold)
                foreach (TextBox box in new[] { caption, totalCount, totalAmount })
                    box.Style.BackgroundColor = Color.FromArgb(238, 242, 247);
        }

        private static TextBox AddText(ReportSectionBase section, string name, double left, double top,
            double width, double height, string value, bool bold, double fontSize)
        {
            TextBox box = new TextBox
            {
                Name = name, Location = new PointU(Unit.Cm(left), Unit.Cm(top)),
                Size = new SizeU(Unit.Cm(width), Unit.Cm(height)), Value = value,
                CanGrow = true, CanShrink = false
            };
            box.Style.Font.Bold = bold;
            box.Style.Font.Size = Unit.Point(fontSize);
            box.Style.VerticalAlign = VerticalAlign.Middle;
            box.Style.Padding.Left = Unit.Point(3);
            box.Style.Padding.Right = Unit.Point(3);
            section.Items.Add(box);
            return box;
        }

        private const string SnapshotQuery = @"
SELECT
    x.Data.value('(/BillingDistributionReportData/BatchName/text())[1]', 'nvarchar(200)') AS BatchName,
    x.Data.value('(/BillingDistributionReportData/SourceFileName/text())[1]', 'nvarchar(512)') AS SourceFileName,
    x.Data.value('(/BillingDistributionReportData/BranchName/text())[1]', 'nvarchar(512)') AS BranchName,
    x.Data.value('(/BillingDistributionReportData/StateLabel/text())[1]', 'nvarchar(512)') AS StateLabel,
    x.Data.value('(/BillingDistributionReportData/GeneratedAtText/text())[1]', 'nvarchar(100)') AS GeneratedAtText,
    x.Data.value('(/BillingDistributionReportData/GeneratedBy/text())[1]', 'nvarchar(256)') AS GeneratedBy,
    x.Data.value('(/BillingDistributionReportData/ProposalDateText/text())[1]', 'nvarchar(100)') AS ProposalDateText,
    x.Data.value('(/BillingDistributionReportData/ApprovalDateText/text())[1]', 'nvarchar(100)') AS ApprovalDateText,
    x.Data.value('(/BillingDistributionReportData/ApprovedBy/text())[1]', 'nvarchar(256)') AS ApprovedBy,
    x.Data.value('(/BillingDistributionReportData/SignatureNote/text())[1]', 'nvarchar(2000)') AS SignatureNote,
    x.Data.value('(/BillingDistributionReportData/AssignedCount/text())[1]', 'int') AS AssignedCount,
    x.Data.value('(/BillingDistributionReportData/ExcludedCount/text())[1]', 'int') AS ExcludedCount,
    x.Data.value('(/BillingDistributionReportData/OtherCount/text())[1]', 'int') AS OtherCount,
    x.Data.value('(/BillingDistributionReportData/TotalCount/text())[1]', 'int') AS TotalCount,
    x.Data.value('(/BillingDistributionReportData/AssignedAmount/text())[1]', 'decimal(28,2)') AS AssignedAmount,
    x.Data.value('(/BillingDistributionReportData/ExcludedAmount/text())[1]', 'decimal(28,2)') AS ExcludedAmount,
    x.Data.value('(/BillingDistributionReportData/OtherAmount/text())[1]', 'decimal(28,2)') AS OtherAmount,
    x.Data.value('(/BillingDistributionReportData/TotalAmount/text())[1]', 'decimal(28,2)') AS TotalAmount,
    r.Data.value('(CategorySort/text())[1]', 'int') AS CategorySort,
    r.Data.value('(OfficeKey/text())[1]', 'nvarchar(100)') AS OfficeKey,
    r.Data.value('(GroupName/text())[1]', 'nvarchar(512)') AS GroupName,
    r.Data.value('(RowNumber/text())[1]', 'int') AS RowNumber,
    r.Data.value('(Signature/text())[1]', 'nvarchar(100)') AS Signature,
    r.Data.value('(SignatureBeforeApproval/text())[1]', 'nvarchar(100)') AS SignatureBeforeApproval,
    r.Data.value('(DebtorName/text())[1]', 'nvarchar(1024)') AS DebtorName,
    r.Data.value('(CustomerNumber/text())[1]', 'nvarchar(256)') AS CustomerNumber,
    r.Data.value('(Amount/text())[1]', 'decimal(28,2)') AS Amount,
    r.Data.value('(CaseCount/text())[1]', 'int') AS CaseCount,
    r.Data.value('(Note/text())[1]', 'nvarchar(2000)') AS Note,
    r.Data.value('(WienaCaseId/text())[1]', 'int') AS WienaCaseId
FROM dbo.BillingDistributionReportSnapshot AS s
-- Older snapshots declared UTF-8 despite being stored as NVARCHAR. Remove only
-- the leading XML declaration; keep all report content as Unicode.
CROSS APPLY (SELECT CASE
    WHEN LEFT(s.ReportXml, 5) = N'<?xml'
        AND SUBSTRING(s.ReportXml, 6, 1) IN (N' ', NCHAR(9), NCHAR(10), NCHAR(13))
        AND CHARINDEX(N'?>', s.ReportXml) > 0
    THEN STUFF(s.ReportXml, 1, CHARINDEX(N'?>', s.ReportXml) + 1, N'')
    ELSE s.ReportXml END AS Payload) AS document
CROSS APPLY (SELECT CAST(document.Payload AS xml) AS Data) AS x
CROSS APPLY x.Data.nodes('/BillingDistributionReportData/Rows/BillingDistributionReportRow') AS r(Data)
WHERE s.ReportId = @ReportId";
    }
}
