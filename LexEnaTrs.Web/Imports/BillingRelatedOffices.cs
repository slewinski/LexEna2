using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Data.EntityClient;
using System.Data.SqlClient;
using System.Linq;
using System.ServiceModel.DomainServices.Server;
using WienaDB.Models;

namespace LexEnaTrs.Web
{
    public partial class LexEnaMeritumDomainService
    {
        [Invoke, RequiresAuthentication]
        public string GetBillingRelatedOffices(int unitId)
        {
            try
            {
                if (unitId <= 0 || !ObjectContext.JednostkaWindykacji.Any(u => u.Id == unitId))
                    throw new InvalidOperationException("Najpierw zapisz jednostkę windykacji.");
                int[] ids = ObjectContext.JednostkaWindykacjiPowiazana
                    .Where(r => r.JednostkaWindykacjiId == unitId).Select(r => r.WienaFirmaId).OrderBy(id => id).ToArray();
                return Utils.SerializeToString(ids, typeof(int[]));
            }
            catch (Exception ex) { return BatchError(ex); }
        }

        [Invoke, RequiresAuthentication]
        public string SaveBillingRelatedOffices(int unitId, int expectedWienaFirmaId, int[] originalIds, int[] relatedIds)
        {
            try
            {
                if (unitId <= 0) throw new InvalidOperationException("Najpierw zapisz jednostkę windykacji.");
                var connection = (EntityConnection)ObjectContext.Connection;
                if (connection.State != ConnectionState.Open) connection.Open();
                using (var transaction = connection.BeginTransaction(IsolationLevel.Serializable))
                {
                    // Lock the persisted parent before reading its primary office. Main
                    // office edits and two editors of this list cannot pass one another.
                    ObjectContext.ExecuteStoreCommand(
                        "SELECT Id FROM dbo.JednostkaWindykacji WITH (UPDLOCK, HOLDLOCK) WHERE Id = @id",
                        new SqlParameter("@id", unitId));
                    var unit = ObjectContext.JednostkaWindykacji.SingleOrDefault(u => u.Id == unitId);
                    if (unit == null) throw new InvalidOperationException("Nie znaleziono jednostki windykacji. Odśwież konfigurację.");
                    // The configuration is small. Serialize its writes so ownership checks
                    // also cover related offices currently absent from the table.
                    ObjectContext.ExecuteStoreCommand(
                        "SELECT TOP (1) WienaFirmaId FROM dbo.JednostkaWindykacjiPowiazana WITH (TABLOCKX, HOLDLOCK)");
                    var allLinks = ObjectContext.JednostkaWindykacjiPowiazana.ToList();
                    int[] activeIds;
                    using (var wiena = new wiena_centralEntities())
                        activeIds = wiena.firma.Where(f => f.typ == 9 && f.aktywna == 1).Select(f => f.ident).ToArray();
                    int[] desired = ValidateBillingRelatedOfficeSelection(unit, expectedWienaFirmaId,
                        originalIds, relatedIds, allLinks, activeIds);
                    var wanted = new HashSet<int>(desired);
                    var previous = allLinks.Where(r => r.JednostkaWindykacjiId == unitId).ToArray();
                    foreach (var link in previous.Where(r => !wanted.Contains(r.WienaFirmaId)))
                        ObjectContext.JednostkaWindykacjiPowiazana.DeleteObject(link);
                    var oldIds = new HashSet<int>(previous.Select(r => r.WienaFirmaId));
                    foreach (int id in desired.Where(id => !oldIds.Contains(id)))
                        ObjectContext.JednostkaWindykacjiPowiazana.AddObject(new JednostkaWindykacjiPowiazana
                        {
                            WienaFirmaId = id, JednostkaWindykacjiId = unitId
                        });
                    ObjectContext.SaveChanges();
                    transaction.Commit();
                    return Utils.SerializeToString(desired, typeof(int[]));
                }
            }
            catch (Exception ex) { return BatchError(ex); }
        }

        private static int[] ValidateBillingRelatedOfficeSelection(JednostkaWindykacji unit,
            int expectedWienaFirmaId, int[] originalIds, int[] relatedIds,
            IEnumerable<JednostkaWindykacjiPowiazana> allLinks, IEnumerable<int> activeOfficeIds)
        {
            if (unit == null || unit.Id <= 0 || unit.TypJednostki != 1 || !unit.WienaFirmaId.HasValue || unit.WienaFirmaId.Value <= 0)
                throw new ValidationException("Kancelarie powiązane wymagają zapisanej zewnętrznej jednostki z wybraną kancelarią w Wienie.");
            if (unit.WienaFirmaId.Value != expectedWienaFirmaId)
                throw new ValidationException("Zmieniono kancelarię główną w konfiguracji. Odśwież jednostkę przed zapisaniem powiązań.");
            if (originalIds == null || relatedIds == null || originalIds.Any(id => id <= 0) || relatedIds.Any(id => id <= 0) ||
                originalIds.Distinct().Count() != originalIds.Length || relatedIds.Distinct().Count() != relatedIds.Length)
                throw new ValidationException("Lista kancelarii powiązanych zawiera nieprawidłowe lub powtórzone identyfikatory.");
            var links = allLinks.ToArray();
            var current = new HashSet<int>(links.Where(r => r.JednostkaWindykacjiId == unit.Id).Select(r => r.WienaFirmaId));
            if (!current.SetEquals(originalIds))
                throw new ValidationException("Inny użytkownik zmienił kancelarie powiązane. Odśwież listę i wprowadź zmiany ponownie.");
            if (relatedIds.Contains(unit.WienaFirmaId.Value))
                throw new ValidationException("Kancelaria w Wienie nie może być jednocześnie kancelarią powiązaną tej samej jednostki.");
            var wanted = new HashSet<int>(relatedIds);
            if (links.Any(r => r.JednostkaWindykacjiId != unit.Id && wanted.Contains(r.WienaFirmaId)))
                throw new ValidationException("Wybrana kancelaria powiązana jest już przypisana do innej jednostki windykacji.");
            var active = new HashSet<int>(activeOfficeIds);
            // Existing links remain readable/removable when an office becomes inactive.
            // Only adding an office requires that it is in the current main-office lookup.
            if (relatedIds.Any(id => !current.Contains(id) && !active.Contains(id)))
                throw new ValidationException("Nową kancelarię powiązaną wybierz z listy aktywnych kancelarii Wieny.");
            return relatedIds.OrderBy(id => id).ToArray();
        }

        private void ValidateRelatedOfficeParent(JednostkaWindykacji unit)
        {
            var relatedIds = ObjectContext.JednostkaWindykacjiPowiazana
                .Where(r => r.JednostkaWindykacjiId == unit.Id).Select(r => r.WienaFirmaId).ToArray();
            if (relatedIds.Length == 0) return;
            if (unit.TypJednostki != 1 || !unit.WienaFirmaId.HasValue || unit.WienaFirmaId.Value <= 0)
                throw new ValidationException("Najpierw usuń kancelarie powiązane, zanim usuniesz kancelarię w Wienie lub zmienisz typ jednostki.");
            if (relatedIds.Contains(unit.WienaFirmaId.Value))
                throw new ValidationException("Wybrana kancelaria w Wienie jest już kancelarią powiązaną tej jednostki. Najpierw usuń to powiązanie.");
        }
    }
}
