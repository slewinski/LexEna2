using System;
using System.Configuration;
using System.Data;
using System.Data.EntityClient;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using System.ServiceModel.DomainServices.Server;
using WienaDB.Models;

namespace LexEnaTrs.Web
{
    public partial class LexEnaMeritumDomainService
    {
        [Invoke, RequiresAuthentication]
        public string GetBillingExclusionOffice(int firma)
        {
            try
            {
                ValidateBillingExclusionConfigurationCompany(firma, ConfigurationManager.AppSettings["RunMode"]);
                return ReadBillingExclusionOffice(firma).GetValueOrDefault().ToString(CultureInfo.InvariantCulture);
            }
            catch (Exception ex) { return BatchError(ex); }
        }

        [Invoke, RequiresAuthentication]
        public string SaveBillingExclusionOffice(int firma, int expectedWienaFirmaId, int wienaFirmaId)
        {
            try
            {
                ValidateBillingExclusionConfigurationCompany(firma, ConfigurationManager.AppSettings["RunMode"]);
                var connection = (EntityConnection)ObjectContext.Connection;
                if (connection.State != ConnectionState.Open) connection.Open();
                using (var transaction = connection.BeginTransaction(IsolationLevel.Serializable))
                {
                    // The range lock also covers the first configuration write. A concurrent
                    // exclusion keeps its configuration read locked until its transaction ends.
                    int? current = ReadBillingExclusionOfficeFromStorage(firma, true);
                    ValidateBillingExclusionOfficeSelection(expectedWienaFirmaId, wienaFirmaId, current);
                    if (wienaFirmaId > 0)
                        using (var wiena = new wiena_centralEntities())
                            ValidateBillingExclusionOffice(wiena.firma.SingleOrDefault(f => f.ident == wienaFirmaId));

                    var office = new SqlParameter("@officeId", SqlDbType.Int)
                    {
                        Value = wienaFirmaId == 0 ? (object)DBNull.Value : wienaFirmaId
                    };
                    ObjectContext.ExecuteStoreCommand(
                        "UPDATE dbo.BillingExclusionConfiguration SET WienaFirmaId = @officeId WHERE Firma = @firma; " +
                        "IF @@ROWCOUNT = 0 INSERT INTO dbo.BillingExclusionConfiguration (Firma, WienaFirmaId) VALUES (@firma, @officeId);",
                        new SqlParameter("@firma", firma), office);
                    transaction.Commit();
                }
                return "OK";
            }
            catch (Exception ex) { return BatchError(ex); }
        }

        private int? ReadBillingExclusionOffice(int firma)
        {
            return ReadBillingExclusionOfficeFromStorage(firma, false);
        }

        private int? ReadBillingExclusionOfficeFromStorage(int firma, bool forUpdate)
        {
            ObjectContext.ExecuteStoreCommand(
                "IF OBJECT_ID(N'dbo.BillingExclusionConfiguration', N'U') IS NULL " +
                "RAISERROR(N'Brak tabeli konfiguracji kancelarii EZRM. Wykonaj skrypt 007_ExclusionOffice_LexEna.sql w bazie LexEna.', 16, 1);");
            var output = new SqlParameter("@officeId", SqlDbType.Int) { Direction = ParameterDirection.Output };
            // Use scalar output parameters: materializing a store query would trigger
            // legacy EF object-space discovery alongside the separate Wiena model.
            ObjectContext.ExecuteStoreCommand(
                "SET @officeId = NULL; SELECT @officeId = WienaFirmaId FROM dbo.BillingExclusionConfiguration " +
                (forUpdate ? "WITH (UPDLOCK, HOLDLOCK) " : String.Empty) + "WHERE Firma = @firma;",
                output, new SqlParameter("@firma", firma));
            if (output.Value == null || output.Value == DBNull.Value) return null;
            int id = Convert.ToInt32(output.Value, CultureInfo.InvariantCulture);
            if (id <= 0) throw new InvalidOperationException("Nieprawidłowa kancelaria EZRM w konfiguracji jednostek windykacji.");
            return id;
        }

        private static void ValidateBillingExclusionOfficeSelection(int expectedWienaFirmaId, int wienaFirmaId, int? currentWienaFirmaId)
        {
            if (expectedWienaFirmaId < 0 || wienaFirmaId < 0 || (currentWienaFirmaId.HasValue && currentWienaFirmaId.Value <= 0))
                throw new InvalidOperationException("Nieprawidłowy identyfikator kancelarii EZRM. Wybierz kancelarię z listy albo brak przypisania.");
            if (expectedWienaFirmaId != currentWienaFirmaId.GetValueOrDefault())
                throw new InvalidOperationException("Inny użytkownik zmienił domyślną kancelarię EZRM. Odśwież ustawienie i wybierz kancelarię ponownie.");
        }

        private static void ValidateBillingExclusionOffice(firma office)
        {
            if (office == null || office.ident <= 0 || office.typ != 9 || office.aktywna != 1)
                throw new InvalidOperationException("Domyślna kancelaria EZRM nie jest aktywną kancelarią w Wienie. Popraw ustawienie w Konfiguracja → Jednostki windykacji.");
        }

        private static void ValidateBillingExclusionConfigurationCompany(int requestedFirma, string runMode)
        {
            // LexEna.aspx passes this same server setting to App.Application_Startup,
            // which sets UserProfile.Firma and then LexEnaKonfiguracja.Firma.
            int? configuredFirma = null;
            foreach (string part in (runMode ?? String.Empty).Split(';'))
            {
                string[] pair = part.Split(new[] { '=' }, 2);
                if (pair.Length != 2 || !String.Equals(pair[0].Trim(), "Firma", StringComparison.OrdinalIgnoreCase)) continue;
                int parsed;
                if (configuredFirma.HasValue || !Int32.TryParse(pair[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed))
                    throw new InvalidOperationException("Nieprawidłowe ustawienie firmy aplikacji. Sprawdź parametr RunMode na serwerze.");
                configuredFirma = parsed;
            }
            if (!configuredFirma.HasValue || configuredFirma.Value <= 0 || requestedFirma != configuredFirma.Value)
                throw new InvalidOperationException("Konfiguracja kancelarii EZRM jest dostępna tylko dla firmy tej aplikacji.");
        }
    }
}
