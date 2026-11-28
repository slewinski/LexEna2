using System;
using System.Data;
using System.Data.SqlClient;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml.Serialization;
using LexEnaTrs.Web;
using LexEnaTrs.Web.Models;

// Runs the actual report projection against synthetic rows on a disposable LocalDB
// instance created by the runner. It never reads application connection strings.
internal static class ReportXmlSqlRegressionTests
{
    private static int Main(string[] args)
    {
        try
        {
            if (args.Length != 3) throw new ArgumentException("Expected Web bin, Reporting bin and the disposable instance name.");
            string webBin = Path.GetFullPath(args[0]);
            string reportBin = Path.GetFullPath(args[1]);
            string instance = args[2];
            if (!System.Text.RegularExpressions.Regex.IsMatch(instance, "^LexEnaReportXmlTest_[a-f0-9]{32}$"))
                throw new InvalidOperationException("Only an isolated regression-test LocalDB instance may be used.");
            AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs e)
            {
                string name = new AssemblyName(e.Name).Name + ".dll";
                string path = Path.Combine(webBin, name);
                if (!File.Exists(path)) path = Path.Combine(reportBin, name);
                return File.Exists(path) ? Assembly.LoadFrom(path) : null;
            };
            Assembly web = Assembly.LoadFrom(Path.Combine(webBin, "LexEnaTrs.Web.dll"));
            Assembly reporting = Assembly.LoadFrom(Path.Combine(reportBin, "LexEnaReporting.dll"));
            Run(web, reporting, instance);
            Console.WriteLine("PASS: actual SQL XML conversion and report query for legacy UTF-8, UTF-16 and declaration-free snapshots; synthetic data only.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("FAIL: " + ex);
            return 1;
        }
    }

    private static void Run(Assembly web, Assembly reporting, string instance)
    {
        var data = Fixture();
        string legacy = Utils.SerializeToString(data, typeof(BillingDistributionReportData));
        Assert(legacy.StartsWith("<?xml") && legacy.Contains("encoding=\"utf-8\""), "The old serializer no longer reproduces the legacy encoding declaration.");
        var service = web.GetType("LexEnaTrs.Web.LexEnaMeritumDomainService", true);
        var serializer = service.GetMethod("SerializeBillingDistributionReportData", BindingFlags.Static | BindingFlags.NonPublic);
        Assert(serializer != null, "Rebuild Web: missing report-specific serializer.");
        string current = (string)serializer.Invoke(null, new object[] { data });
        Assert(!current.TrimStart().StartsWith("<?xml", StringComparison.Ordinal), "New report still declares a byte encoding for nvarchar storage.");
        string unicode;
        using (var writer = new StringWriter())
        {
            new XmlSerializer(typeof(BillingDistributionReportData)).Serialize(writer, data);
            unicode = writer.ToString();
        }
        Type report = reporting.GetType("LexEnaReporting.BillingDistribution.BillingDistributionReport", true);
        var queryField = report.GetField("SnapshotQuery", BindingFlags.Static | BindingFlags.NonPublic);
        Assert(queryField != null, "Missing production report query.");
        string query = (string)queryField.GetRawConstantValue();
        const string tableName = "dbo.BillingDistributionReportSnapshot";
        Assert(query.Contains(tableName), "Unexpected report data source.");
        // The query itself is unchanged; only its physical table is replaced with
        // a local variable containing the same columns and synthetic snapshots.
        query = "DECLARE @snapshots TABLE (ReportId uniqueidentifier NOT NULL, ReportXml nvarchar(max) NOT NULL); " +
            "INSERT INTO @snapshots VALUES (@ReportId, @ReportXml), (@OtherId, @OtherXml); " +
            query.Replace(tableName, "@snapshots");
        var connectionString = new SqlConnectionStringBuilder
        {
            DataSource = @"(localdb)\" + instance,
            InitialCatalog = "master", IntegratedSecurity = true, Pooling = false,
            ConnectTimeout = 20, ApplicationName = "LexEna report XML regression"
        };
        using (var connection = new SqlConnection(connectionString.ToString()))
        {
            connection.Open();
            bool originalFailure = false;
            try { AssertCast(connection, legacy); }
            catch (SqlException ex)
            {
                originalFailure = ex.Number == 9402;
                if (!originalFailure) throw;
            }
            Assert(originalFailure, "The original nvarchar/UTF-8 mismatch did not reproduce SQL error 9402.");
            Console.WriteLine("PASS: original serializer reproduces SQL error 9402 before applying the corrected query.");
            AssertCast(connection, current);
            AssertCast(connection, unicode);
            AssertProjection(connection, query, legacy, data);
            AssertProjection(connection, query, current, data);
            AssertProjection(connection, query, unicode, data);

            // Declaration removal must not modify body text that happens to name
            // the same encoding, including text represented as CDATA.
            string cdata = legacy.Replace("<Note>encoding=\"utf-8\" pozostaje tekstem.</Note>",
                "<Note><![CDATA[encoding=\"utf-8\" pozostaje tekstem.]]></Note>");
            Assert(cdata.Contains("<![CDATA["), "CDATA regression fixture was not constructed.");
            AssertProjection(connection, query, cdata, data);
            string processingInstruction = "<?xml-stylesheet type=\"text/xsl\" href=\"test-only.xsl\"?>" + current;
            AssertProjection(connection, query, processingInstruction, data);
            bool malformedRejected = false;
            try { AssertProjection(connection, query, "<?xml version=\"1.0\" encoding=\"utf-8\"?><broken>", data); }
            catch (SqlException) { malformedRejected = true; }
            Assert(malformedRejected, "Malformed report XML was silently accepted.");
            Console.WriteLine("PASS: current serialization, existing snapshots, Unicode identifiers and decimals survive the actual report SQL; malformed XML remains rejected.");
        }
    }

    private static void AssertCast(SqlConnection connection, string xml)
    {
        using (var command = new SqlCommand("DECLARE @parsed xml = CAST(@xml AS xml); SELECT @parsed.value('(/BillingDistributionReportData/BatchName/text())[1]', 'nvarchar(200)')", connection))
        {
            command.Parameters.Add("@xml", SqlDbType.NVarChar, -1).Value = xml;
            Assert((string)command.ExecuteScalar() == "Paczka Łódź & Żary", "XML conversion changed the package name.");
        }
    }

    private static void AssertProjection(SqlConnection connection, string query, string xml, BillingDistributionReportData expected)
    {
        using (var command = new SqlCommand(query, connection))
        {
            command.CommandTimeout = 30;
            command.Parameters.Add("@ReportId", SqlDbType.UniqueIdentifier).Value = Guid.NewGuid();
            command.Parameters.Add("@ReportXml", SqlDbType.NVarChar, -1).Value = xml;
            command.Parameters.Add("@OtherId", SqlDbType.UniqueIdentifier).Value = Guid.NewGuid();
            command.Parameters.Add("@OtherXml", SqlDbType.NVarChar, -1).Value = xml.Replace("Paczka Łódź &amp; Żary", "OTHER REPORT");
            using (var reader = command.ExecuteReader())
            {
                int count = 0;
                decimal amount = 0m;
                while (reader.Read())
                {
                    var row = expected.Rows.Single(r => r.WienaCaseId == (int)reader["WienaCaseId"]);
                    Assert((string)reader["BatchName"] == expected.BatchName, "ReportId filtering or header text changed.");
                    Assert((string)reader["DebtorName"] == row.DebtorName, "Polish or supplementary Unicode characters changed.");
                    Assert((string)reader["CustomerNumber"] == row.CustomerNumber, "Customer identifier lost leading zeroes.");
                    Assert((string)reader["Signature"] == row.Signature, "A Wiena signature changed.");
                    Assert((string)reader["Note"] == row.Note, "Encoding normalization modified report body text.");
                    Assert((decimal)reader["Amount"] == row.Amount, "The numeric report amount changed.");
                    Assert((decimal)reader["TotalAmount"] == expected.TotalAmount, "Header total changed.");
                    amount += (decimal)reader["Amount"];
                    count++;
                }
                Assert(count == 2 && amount == expected.TotalAmount, "Report SQL omitted or duplicated rows.");
            }
        }
    }

    private static BillingDistributionReportData Fixture()
    {
        return new BillingDistributionReportData
        {
            BatchName = "Paczka Łódź & Żary", SourceFileName = "należności.xml", BranchName = "Gdańsk Śródmieście",
            StateLabel = "PROPOZYCJA PODZIAŁU", GeneratedAtText = "17.11.2026 12:00:00", GeneratedBy = "Test Żółć",
            ProposalDateText = "17.11.2026 11:00:00", ApprovalDateText = "—", ApprovedBy = String.Empty,
            SignatureNote = "Kwoty z XML; podgląd bez rezerwacji numerów.",
            AssignedCount = 1, AssignedAmount = 1234.56m, ExcludedCount = 1, ExcludedAmount = 5.56m,
            OtherCount = 0, OtherAmount = 0m, TotalCount = 2, TotalAmount = 1240.12m,
            Rows = new[]
            {
                new BillingDistributionReportRow { CategorySort = 0, OfficeKey = "OFFICE:10", GroupName = "Kancelaria Łódź",
                    RowNumber = 1, WienaCaseId = 701, Signature = "KA-1/2026", SignatureBeforeApproval = "POCZ-1/2026",
                    DebtorName = "Żaneta Łącka & Syn \uD83D\uDE42", CustomerNumber = "0000012345", Amount = 1234.56m,
                    CaseCount = 1, Note = "encoding=\"utf-8\" pozostaje tekstem." },
                new BillingDistributionReportRow { CategorySort = 1, OfficeKey = "EZRM", GroupName = "Wykluczone — EZRM",
                    RowNumber = 1, WienaCaseId = 702, Signature = "EZRM-9/2026", SignatureBeforeApproval = "POCZ-2/2026",
                    DebtorName = "Dłużnik wykluczony", CustomerNumber = "0000000007", Amount = 5.56m,
                    CaseCount = 1, Note = "Wykluczona sprawa. Tekst <?xml version=\"1.0\" encoding=\"utf-8\"?> pozostaje danymi." }
            }
        };
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
