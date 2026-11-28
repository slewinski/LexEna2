using System;
using System.Collections;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using Excel;
using LexEnaReporting.BillingDistribution;
using Telerik.Reporting;
using Telerik.Reporting.Processing;

// Exercise the actual installed Telerik renderer without a database connection.
internal static class ReportRenderingSmokeTests
{
    private static int Main(string[] args)
    {
        try
        {
            if (args.Length != 3) throw new ArgumentException("Expected reporting bin, output folder and Excel reader assembly.");
            string bin = Path.GetFullPath(args[0]);
            AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs e)
            {
                if (new AssemblyName(e.Name).Name == "Excel") return Assembly.LoadFrom(args[2]);
                string path = Path.Combine(bin, new AssemblyName(e.Name).Name + ".dll");
                return File.Exists(path) ? Assembly.LoadFrom(path) : null;
            };
            Run(Path.GetFullPath(args[1]));
            Console.WriteLine("PASS: Telerik PDF and Excel XLS rendering, grouping, remarks with prior signature, numeric amounts and safe text; no database connections.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("FAIL: " + ex);
            return 1;
        }
    }

    private static void Run(string output)
    {
        Directory.CreateDirectory(output);
        var report = new BillingDistributionReport();
        report.DataSource = Fixture();
        var source = new InstanceReportSource { ReportDocument = report };
        source.Parameters.Add("ReportId", Guid.NewGuid().ToString("D"));
        var processor = new ReportProcessor();
        RenderingResult excel = processor.RenderReport("XLS", source, new Hashtable());
        Assert(!excel.HasErrors, "Excel rendering failed: " + String.Join("; ", excel.Errors.Select(e => e.Message)));
        File.WriteAllBytes(Path.Combine(output, "BillingDistributionReport.xls"), excel.DocumentBytes);
        RenderingResult pdf = processor.RenderReport("PDF", source, new Hashtable());
        Assert(!pdf.HasErrors, "PDF rendering failed: " + String.Join("; ", pdf.Errors.Select(e => e.Message)));
        Assert(pdf.DocumentBytes.Length > 1000 && System.Text.Encoding.ASCII.GetString(pdf.DocumentBytes, 0, 4) == "%PDF", "PDF export is empty or invalid.");
        File.WriteAllBytes(Path.Combine(output, "BillingDistributionReport.pdf"), pdf.DocumentBytes);
        var streams = new List<Stream>();
        try
        {
            string documentName;
            bool rendered = processor.RenderReport("IMAGE", source,
                new Hashtable { { "OutputFormat", "PNG" }, { "DpiX", 120 }, { "DpiY", 120 } },
                delegate(string name, string extension, System.Text.Encoding encoding, string mimeType)
                {
                    Stream stream = File.Create(Path.Combine(output, "BillingDistributionReport-page" + (streams.Count + 1) + "." + extension));
                    streams.Add(stream);
                    return stream;
                }, out documentName);
            Assert(rendered && streams.Count > 0, "Image preview failed.");
        }
        finally { foreach (Stream stream in streams) stream.Dispose(); }
        AssertExcel(excel.DocumentBytes);

        // An all-excluded package still renders its section and zero office totals.
        report.DataSource = Fixture().AsEnumerable().Where(r => (int)r["CategorySort"] == 1).CopyToDataTable();
        RenderingResult excludedOnly = processor.RenderReport("XLS", source, new Hashtable());
        Assert(!excludedOnly.HasErrors && excludedOnly.DocumentBytes.Length > 1000, "All-excluded package failed to render.");
    }

    private static DataTable Fixture()
    {
        var table = new DataTable("ReportRows");
        string[] text = { "BatchName", "SourceFileName", "BranchName", "StateLabel", "GeneratedAtText", "GeneratedBy", "ProposalDateText", "ApprovalDateText", "ApprovedBy", "SignatureNote", "OfficeKey", "GroupName", "Signature", "SignatureBeforeApproval", "DebtorName", "CustomerNumber", "Note" };
        foreach (string name in text) table.Columns.Add(name, typeof(string));
        foreach (string name in new[] { "AssignedCount", "ExcludedCount", "OtherCount", "TotalCount", "CategorySort", "RowNumber", "CaseCount", "WienaCaseId" }) table.Columns.Add(name, typeof(int));
        foreach (string name in new[] { "AssignedAmount", "ExcludedAmount", "OtherAmount", "TotalAmount", "Amount" }) table.Columns.Add(name, typeof(decimal));
        AddRow(table, 0, "office10", "Kancelaria Alfa — Oddział Gdańsk", 1, "KA-101/2026", "POCZ-1/2026", "Żaneta Łącka i Wspólnicy Spółka z ograniczoną odpowiedzialnością — Administracja nieruchomości przy ulicy Długiej w Gdańsku", "0000123456789", 100.25m, 1, "Przypisano na podstawie zgodności PESEL, NIP, nr kontrahenta ze sprawą KA-5/2025.");
        AddRow(table, 0, "office10", "Kancelaria Alfa — Oddział Gdańsk", 2, "KA-102/2026", "POCZ-2/2026", "=1+1", "0000000007", 200.50m, 1, "");
        AddRow(table, 0, "office20", "Kancelaria Beta", 1, "KB-19/2026", "POCZ-3/2026", "Jan Kowalski", "C-003", 80.25m, 1, "Ręczna zmiana kancelarii.");
        AddRow(table, 0, "office30", "Kancelaria bez przydzielonych spraw", 0, "", "", "", "", 0m, 0, "Brak przydzielonych spraw.");
        AddRow(table, 1, "EZRM", "Sprawy wykluczone — EZRM", 1, "EZRM-18/2026", "POCZ-4/2026", "Anna Żółć", "00000999", 35.50m, 1, "");
        AddRow(table, 2, "OTHER", "Pozostałe / nieprzydzielone", 1, "POCZ-5/2026", "POCZ-5/2026", "Adam Nowak", "C-005", 12.75m, 1, "Brak aktualnego przypisania; po weryfikacji danych ponownie zaproponuj podział.");
        return table;
    }

    private static void AddRow(DataTable table, int category, string office, string group, int rowNumber,
        string signature, string previous, string debtor, string customer, decimal amount, int count, string note)
    {
        DataRow row = table.NewRow();
        foreach (System.Data.DataColumn column in table.Columns) if (column.DataType == typeof(string)) row[column] = String.Empty;
        row["BatchName"] = "Paczka testowa – Gdańsk / listopad 2026";
        row["SourceFileName"] = "import_spraw_oplaty_eksploatacyjne_i_rozliczenia_za_dostawy_mediow_listopad_2026.xml";
        row["BranchName"] = "Oddział Gdańsk — Administracja Zasobów Mieszkaniowych i Rozliczeń Należności";
        row["StateLabel"] = "Propozycja podziału — NIEZATWIERDZONA";
        row["GeneratedAtText"] = "2026-11-16 12:35:00";
        row["GeneratedBy"] = "Użytkownik testowy";
        row["ProposalDateText"] = "2026-11-16 12:30:00";
        row["ApprovalDateText"] = "—";
        row["SignatureNote"] = "Sygnatury docelowe przydzielonych spraw są podglądem numeracji i nie stanowią potwierdzenia dekretacji do Wieny. Ostateczne numery będą nadane podczas zatwierdzania podziału. Sygnatury EZRM odzwierciedlają wykluczenia już zapisane w Wienie. Kwoty pochodzą z należności zapisanych w XML paczki, a nie z bieżącego salda księgowego.";
        row["AssignedCount"] = 3; row["ExcludedCount"] = 1; row["OtherCount"] = 1; row["TotalCount"] = 5;
        row["AssignedAmount"] = 381m; row["ExcludedAmount"] = 35.50m; row["OtherAmount"] = 12.75m; row["TotalAmount"] = 429.25m;
        row["CategorySort"] = category; row["OfficeKey"] = office; row["GroupName"] = group; row["RowNumber"] = rowNumber;
        row["Signature"] = signature; row["SignatureBeforeApproval"] = previous; row["DebtorName"] = debtor;
        row["CustomerNumber"] = customer; row["Amount"] = amount; row["CaseCount"] = count; row["Note"] = note;
        row["WienaCaseId"] = count == 0 ? 0 : table.Rows.Count + 1;
        table.Rows.Add(row);
    }

    private static void AssertExcel(byte[] bytes)
    {
        var values = new List<string>();
        var numeric = new List<decimal>();
        var texts = new List<string>();
        using (var stream = new MemoryStream(bytes))
        using (IExcelDataReader reader = ExcelReaderFactory.CreateBinaryReader(stream))
        {
            DataSet workbook = reader.AsDataSet();
            Assert(workbook != null && workbook.Tables.Count > 0, "Excel export contains no readable sheets.");
            foreach (DataTable sheet in workbook.Tables)
                foreach (DataRow row in sheet.Rows)
                    foreach (object value in row.ItemArray)
                    {
                        if (value == null || value == DBNull.Value) continue;
                        string text = Convert.ToString(value, CultureInfo.InvariantCulture);
                        values.Add(text);
                        if (value is string) texts.Add(text);
                        else if (value is double || value is decimal || value is int || value is long)
                            numeric.Add(Convert.ToDecimal(value, CultureInfo.InvariantCulture));
                    }
        }
        // The installed legacy reader 2.1 decodes some BIFF Unicode strings as
        // compressed bytes. Verify their actual BIFF Unicode records as well as
        // the numeric cell values exposed by the reader.
        Assert(HasBiffUnicodeString(bytes, "0000123456789") && HasBiffUnicodeString(bytes, "0000000007"),
            "Customer identifiers lost leading zeroes or were exported as numbers.");
        Assert(HasBiffUnicodeString(bytes, "=1+1") && texts.Any(t => t.StartsWith("=", StringComparison.Ordinal)),
            "Formula-like debtor text was changed or evaluated.");
        Assert(numeric.Contains(100.25m) && numeric.Contains(200.50m) && numeric.Contains(35.50m) && numeric.Contains(429.25m), "Amounts or totals were exported as formatted text instead of numbers.");
        Assert(HasBiffUnicodeString(bytes, "Sprawy wykluczone — EZRM") && HasBiffUnicodeString(bytes, "EZRM-18/2026"), "EZRM section or signature is missing.");
        Assert(HasBiffUnicodeString(bytes, "Kancelaria bez przydzielonych spraw"), "A selected office with no assignments disappeared.");
        Assert(HasBiffUnicodeString(bytes, "Pozostałe / nieprzydzielone"), "Unassigned cases disappeared.");
        Assert(HasBiffUnicodeString(bytes, "Uwagi") && HasBiffUnicodeString(bytes,
            "Przypisano na podstawie zgodności PESEL, NIP, nr kontrahenta ze sprawą KA-5/2025."),
            "Remarks column or the prior case signature is missing.");
        Assert(HasBiffUnicodeString(bytes, "Ręczna zmiana kancelarii."), "Manual assignment remarks disappeared.");
    }

    private static bool HasBiffUnicodeString(byte[] workbook, string expected)
    {
        byte[] text = System.Text.Encoding.Unicode.GetBytes(expected);
        // BIFF8 XLUnicodeString: 16-bit character count, option byte with bit0=1,
        // then UTF-16LE characters. Test strings are short and do not cross records.
        for (int i = 3; i <= workbook.Length - text.Length; i++)
        {
            if ((workbook[i - 3] | (workbook[i - 2] << 8)) != expected.Length || (workbook[i - 1] & 1) == 0) continue;
            int j = 0;
            while (j < text.Length && workbook[i + j] == text[j]) j++;
            if (j == text.Length) return true;
        }
        return false;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
