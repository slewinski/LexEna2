using System;
using System.Data;
using System.Data.EntityClient;
using System.Data.Objects;
using System.Data.SqlClient;
using System.Globalization;
using System.IO;
using System.Linq;
using System.ServiceModel.DomainServices.Server;
using System.Xml;
using System.Xml.Serialization;
using LexEnaTrs.Web.Models;

namespace LexEnaTrs.Web
{
    public partial class LexEnaMeritumDomainService
    {
        [Invoke, RequiresAuthentication]
        public string PrepareBillingDistributionReport(Guid batchId, int firma, Guid proposalId)
        {
            try
            {
                BillingImportBatch batch = FindDistributionBatch(batchId, firma);
                var connection = (EntityConnection)ObjectContext.Connection;
                if (connection.State != ConnectionState.Open) connection.Open();
                using (var transaction = connection.BeginTransaction(IsolationLevel.Serializable))
                {
                    // Use the same batch lock as calculation, exclusion and approval.
                    // A report captures one saved revision without mutating its proposal.
                    ObjectContext.ExecuteStoreCommand(
                        "SELECT Id FROM dbo.BillingImportBatch WITH (UPDLOCK, HOLDLOCK) WHERE Id = @id AND Firma = @firma",
                        new SqlParameter("@id", batchId), new SqlParameter("@firma", firma));
                    ObjectContext.Refresh(RefreshMode.StoreWins, batch);
                    BillingDistribution saved = ValidateBillingDistributionReportRequest(batch, proposalId);
                    if (ExecuteBillingStoreInt(ObjectContext,
                        "SET @billingResult = CASE WHEN OBJECT_ID(N'dbo.BillingDistributionReportSnapshot', N'U') IS NULL THEN 0 ELSE 1 END") != 1)
                        throw new InvalidOperationException("Brak tabeli raportów podziału. Wykonaj skrypt 006_DistributionReport_LexEna.sql w bazie LexEna.");
                    BillingDistribution distribution;
                    if (batch.DistributionState == "Approved")
                    {
                        // An approved report records the actual decree, even when Wiena
                        // or office configuration has changed since its confirmation.
                        distribution = (BillingDistribution)Utils.DeserializeFromString(
                            GetLockedBillingDistribution(batch), typeof(BillingDistribution));
                    }
                    else
                    {
                        distribution = LoadBillingDistribution(batch, firma);
                        if (saved != null)
                            ValidateBillingDistributionReportProposal(saved, distribution);
                        RestoreBillingDistribution(distribution, batch.DistributionXml);
                        BillingDistributionAllocator.RefreshTotals(distribution);
                        LoadDistributionSignaturePreview(distribution);
                    }

                    string login = ServiceContext.User.Identity.Name;
                    if (String.IsNullOrWhiteSpace(login) || login.Length > 256)
                        throw new InvalidOperationException("Nie można ustalić użytkownika przygotowującego raport.");
                    DateTime generatedAt = DateTime.Now;
                    BillingDistributionReportData report = BuildBillingDistributionReportData(batch, distribution, generatedAt, login);
                    string xml = SerializeBillingDistributionReportData(report);
                    Guid reportId = Guid.NewGuid();
                    // A durable snapshot keeps preview and Excel export identical. The
                    // browser supplies only IDs; all report rows are built on the server.
                    int inserted = ObjectContext.ExecuteStoreCommand(
                        "INSERT INTO dbo.BillingDistributionReportSnapshot (ReportId, BatchId, Firma, GeneratedAt, GeneratedBy, ReportXml) " +
                        "VALUES (@reportId, @batchId, @firma, @generatedAt, @generatedBy, @xml)",
                        new SqlParameter("@reportId", reportId), new SqlParameter("@batchId", batch.Id),
                        new SqlParameter("@firma", batch.Firma), new SqlParameter("@generatedAt", generatedAt),
                        new SqlParameter("@generatedBy", SqlDbType.NVarChar, 256) { Value = login },
                        XmlParameter("@xml", xml));
                    if (inserted != 1)
                        throw new InvalidOperationException("Nie udało się zapisać danych raportu. Spróbuj wygenerować raport ponownie.");
                    transaction.Commit();
                    return reportId.ToString();
                }
            }
            catch (Exception ex) { return BatchError(ex); }
        }

        private static string SerializeBillingDistributionReportData(BillingDistributionReportData report)
        {
            if (report == null) throw new ArgumentNullException("report");
            // The snapshot is an NVARCHAR value, not a UTF-8 byte stream. A UTF-8
            // declaration would make SQL Server reject CAST(ReportXml AS xml).
            using (var output = new StringWriter(CultureInfo.InvariantCulture))
            {
                using (var writer = XmlWriter.Create(output, new XmlWriterSettings { OmitXmlDeclaration = true, Indent = true }))
                    new XmlSerializer(typeof(BillingDistributionReportData)).Serialize(writer, report);
                return output.ToString();
            }
        }

        private static BillingDistribution ValidateBillingDistributionReportRequest(BillingImportBatch batch, Guid proposalId)
        {
            if (batch == null || (batch.Status != "Completed" && batch.Status != "Partial"))
                throw new InvalidOperationException("Raport jest dostępny po zakończeniu zapisu paczki w Wienie.");
            if (batch.DistributionState == "Processing")
                throw new InvalidOperationException("Najpierw sprawdź / dokończ dekretację. Raport wymaga potwierdzonego stanu podziału.");
            if (batch.DistributionState != "Planning" && batch.DistributionState != "Approved")
                throw new InvalidOperationException("Nieprawidłowy stan podziału paczki. Odśwież widok.");
            if (String.IsNullOrWhiteSpace(batch.DistributionXml))
            {
                if (batch.DistributionState != "Planning" || proposalId != Guid.Empty)
                    throw new InvalidOperationException("Zapisana propozycja podziału zmieniła się. Odśwież widok przed wygenerowaniem raportu.");
                return null;
            }
            return RequireDistributionProposal(batch, proposalId);
        }

        private static void ValidateBillingDistributionReportProposal(BillingDistribution saved, BillingDistribution current)
        {
            if (saved.Cases.Any(c => c.Eligible))
            {
                ValidateDistributionProposalSnapshot(saved, current, false);
                return;
            }
            // A batch containing only EZRM cases still needs a report. The approval
            // validator deliberately rejects it because there is nothing to decree.
            if (current.Cases.Any(c => c.Eligible))
                throw new InvalidOperationException("Zmieniła się lista spraw kwalifikujących się do podziału. Odśwież dane i ponownie zaproponuj podział.");
        }
    }
}
