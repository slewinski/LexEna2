using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Net;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Telerik.Windows.Controls;
using Telerik.Windows.Data;
using LexEnaTrs;
using LexEnaTrs.Web;
using LexEnaTrs.Web.Models;

namespace LexEnaTrs.Views
{
    public partial class JednostkiKonfigView : UserControl
    {
        private bool symbolsLoading;
        private bool symbolsLoaded;
        private DataFormComboBoxField symbolField;
        private ICollectionView unitCollectionView;
        private ObservableCollection<typSlownikFilter> relatedOfficeChoices;
        private int relatedUnitId;
        private int relatedPrimaryId;
        private int[] originalRelatedIds = new int[0];
        private int relatedRequestVersion;
        private bool relatedLoaded;
        private bool relatedBusy;
        private bool relatedDirty;
        private bool unitEditing;
        private bool unitSaving;
        private readonly ObservableCollection<typSlownikFilter> exclusionOfficeChoices = new ObservableCollection<typSlownikFilter>();
        private ObservableCollection<typSlownikFilter> exclusionOfficeSource;
        private int savedExclusionOfficeId;
        private int selectedExclusionOfficeId;
        private int exclusionOfficeRequestVersion;
        private bool exclusionOfficeLoaded;
        private bool exclusionOfficeBusy;
        private bool updatingExclusionOffice;

        private WienaRelatedOfficeEditor RelatedEditor
        {
            get { return (WienaRelatedOfficeEditor)Resources["RelatedOfficeEditor"]; }
        }

        public JednostkiKonfigView()
        {
            InitializeComponent();
            ExclusionOfficeCombo.ItemsSource = exclusionOfficeChoices;
            JednostkiWindykacjidds.SubmittedChanges += JednostkiWindykacjidds_SubmittedChanges;
            JednostkiWindykacjidds.LoadedData += (sender, args) =>
            {
                AttachUnitNavigationGuard();
                LoadRelatedOffices(false);
            };
            Unloaded += (sender, args) =>
            {
                if (relatedOfficeChoices != null) relatedOfficeChoices.CollectionChanged -= RelatedOfficeChoices_Changed;
                relatedOfficeChoices = null;
                if (exclusionOfficeSource != null) exclusionOfficeSource.CollectionChanged -= ExclusionOfficeChoices_Changed;
                exclusionOfficeSource = null;
                ++exclusionOfficeRequestVersion;
                exclusionOfficeBusy = false;
                exclusionOfficeLoaded = false;
            };
        }

        private void UserControl_Loaded(object sender, RoutedEventArgs e)
        {
            AttachExclusionOfficeChoices();
            if (!exclusionOfficeLoaded && !exclusionOfficeBusy) LoadExclusionOffice();
            if (!symbolsLoaded && !symbolsLoading) LoadSymbols();
        }

        private void AttachExclusionOfficeChoices()
        {
            var configuration = ExclusionOfficePanel.DataContext as wienaConfig;
            var source = configuration == null ? null : configuration.typKancelarieWiena;
            if (source != exclusionOfficeSource)
            {
                if (exclusionOfficeSource != null) exclusionOfficeSource.CollectionChanged -= ExclusionOfficeChoices_Changed;
                exclusionOfficeSource = source;
                if (source != null) source.CollectionChanged += ExclusionOfficeChoices_Changed;
            }
            RefreshExclusionOfficeChoices();
        }

        private void ExclusionOfficeChoices_Changed(object sender, NotifyCollectionChangedEventArgs e)
        {
            RefreshExclusionOfficeChoices();
        }

        private string ExclusionOfficeName(int id)
        {
            if (id == 0) return "Brak przypisania";
            var office = exclusionOfficeSource == null ? null : exclusionOfficeSource.FirstOrDefault(c => c.Numer == id);
            return office == null ? "Kancelaria Wiena ID " + id + " (poza aktualną listą)" : office.Nazwa + " (ID " + id + ")";
        }

        private void RefreshExclusionOfficeChoices()
        {
            updatingExclusionOffice = true;
            try
            {
                exclusionOfficeChoices.Clear();
                exclusionOfficeChoices.Add(new typSlownikFilter { Numer = 0, Nazwa = "Brak przypisania" });
                if (exclusionOfficeSource != null)
                    foreach (var office in exclusionOfficeSource.Where(o => o.Numer > 0).GroupBy(o => o.Numer).Select(g => g.First()))
                        exclusionOfficeChoices.Add(office);
                // A delayed lookup must never turn a saved ID into an empty choice.
                if (selectedExclusionOfficeId > 0 && !exclusionOfficeChoices.Any(c => c.Numer == selectedExclusionOfficeId))
                    exclusionOfficeChoices.Add(new typSlownikFilter { Numer = selectedExclusionOfficeId, Nazwa = ExclusionOfficeName(selectedExclusionOfficeId) });
                ExclusionOfficeCombo.SelectedValue = selectedExclusionOfficeId;
                ExclusionOfficeSaved.Text = exclusionOfficeLoaded ? "Zapisane ustawienie: " + ExclusionOfficeName(savedExclusionOfficeId) : String.Empty;
            }
            finally { updatingExclusionOffice = false; }
            UpdateExclusionOfficeState();
        }

        private void UpdateExclusionOfficeState()
        {
            ExclusionOfficeCombo.IsEnabled = exclusionOfficeLoaded && !exclusionOfficeBusy;
            SaveExclusionOfficeButton.IsEnabled = exclusionOfficeLoaded && !exclusionOfficeBusy &&
                selectedExclusionOfficeId != savedExclusionOfficeId;
            ReloadExclusionOfficeButton.IsEnabled = !exclusionOfficeBusy;
        }

        private void ExclusionOffice_SelectionChanged(object sender, Telerik.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (updatingExclusionOffice || !exclusionOfficeLoaded || exclusionOfficeBusy) return;
            var selected = ExclusionOfficeCombo.SelectedItem as typSlownikFilter;
            if (selected == null) return;
            selectedExclusionOfficeId = selected.Numer;
            ExclusionOfficeStatus.Text = selectedExclusionOfficeId != savedExclusionOfficeId
                ? "Niezapisane ustawienie. Kliknij Zapisz ustawienie EZRM."
                : "Ustawienie zgodne z zapisanym.";
            UpdateExclusionOfficeState();
        }

        private void LoadExclusionOffice()
        {
            if (exclusionOfficeBusy) return;
            int version = ++exclusionOfficeRequestVersion;
            exclusionOfficeBusy = true;
            exclusionOfficeLoaded = false;
            ExclusionOfficeStatus.Text = "Odczyt ustawienia EZRM...";
            UpdateExclusionOfficeState();
            try
            {
                new LexEnaMeritumDomainContext().GetBillingExclusionOffice(LexEnaKonfiguracja.Firma, result =>
                {
                    if (version != exclusionOfficeRequestVersion)
                    {
                        if (result.HasError) result.MarkErrorAsHandled();
                        return;
                    }
                    exclusionOfficeBusy = false;
                    try
                    {
                        if (result.HasError) { result.MarkErrorAsHandled(); throw result.Error; }
                        int id;
                        if (!Int32.TryParse(result.Value, out id) || id < 0)
                            throw new InvalidOperationException(String.IsNullOrWhiteSpace(result.Value) ? "Brak odpowiedzi z serwera." : result.Value);
                        savedExclusionOfficeId = selectedExclusionOfficeId = id;
                        exclusionOfficeLoaded = true;
                        RefreshExclusionOfficeChoices();
                        ExclusionOfficeStatus.Text = "Ustawienie dotyczy kolejnych wykluczeń EZRM. Wcześniejsze sprawy nie są zmieniane.";
                    }
                    catch (Exception ex) { ExclusionOfficeStatus.Text = "Nie odczytano ustawienia EZRM. " + ex.Message; }
                    UpdateExclusionOfficeState();
                }, null);
            }
            catch (Exception ex)
            {
                exclusionOfficeBusy = false;
                ExclusionOfficeStatus.Text = "Nie odczytano ustawienia EZRM. " + ex.Message;
                UpdateExclusionOfficeState();
            }
        }

        private void SaveExclusionOffice_Click(object sender, RoutedEventArgs e)
        {
            if (!SaveExclusionOfficeButton.IsEnabled) return;
            int version = ++exclusionOfficeRequestVersion;
            int desired = selectedExclusionOfficeId;
            exclusionOfficeBusy = true;
            ExclusionOfficeStatus.Text = "Zapisywanie ustawienia EZRM...";
            UpdateExclusionOfficeState();
            try
            {
                new LexEnaMeritumDomainContext().SaveBillingExclusionOffice(LexEnaKonfiguracja.Firma, savedExclusionOfficeId, desired, result =>
                {
                    if (version != exclusionOfficeRequestVersion)
                    {
                        if (result.HasError) result.MarkErrorAsHandled();
                        return;
                    }
                    exclusionOfficeBusy = false;
                    try
                    {
                        if (result.HasError) { result.MarkErrorAsHandled(); throw result.Error; }
                        if (result.Value != "OK")
                            throw new InvalidOperationException(String.IsNullOrWhiteSpace(result.Value) ? "Brak potwierdzenia serwera." : result.Value);
                        savedExclusionOfficeId = desired;
                        RefreshExclusionOfficeChoices();
                        ExclusionOfficeStatus.Text = "Zapisano ustawienie. Będzie użyte przy kolejnych wykluczeniach EZRM.";
                    }
                    catch (Exception ex) { ExclusionOfficeSaveFailed(ex.Message); }
                    UpdateExclusionOfficeState();
                }, null);
            }
            catch (Exception ex)
            {
                exclusionOfficeBusy = false;
                ExclusionOfficeSaveFailed(ex.Message);
                UpdateExclusionOfficeState();
            }
        }

        private void ExclusionOfficeSaveFailed(string message)
        {
            exclusionOfficeLoaded = false;
            ExclusionOfficeStatus.Text = "Nie potwierdzono zapisu ustawienia EZRM. " + message + " Kliknij Odśwież, aby sprawdzić zapisany stan.";
        }

        private void ReloadExclusionOffice_Click(object sender, RoutedEventArgs e)
        {
            if (exclusionOfficeBusy) return;
            if (selectedExclusionOfficeId == savedExclusionOfficeId) { LoadExclusionOffice(); return; }
            RadWindow.Confirm(new DialogParameters
            {
                Header = "Kancelaria dla spraw EZRM",
                Content = "Odrzucić niezapisany wybór kancelarii EZRM i odczytać ustawienie z serwera?",
                OkButtonContent = "Odrzuć i odśwież", CancelButtonContent = "Zachowaj wybór",
                Closed = (dialog, args) => { if (args.DialogResult == true && !exclusionOfficeBusy) LoadExclusionOffice(); }
            });
        }

        private void AttachUnitNavigationGuard()
        {
            var view = JednostkiWindykacjidds.DataView as ICollectionView;
            if (view == unitCollectionView) return;
            if (unitCollectionView != null) unitCollectionView.CurrentChanging -= Units_CurrentChanging;
            unitCollectionView = view;
            if (unitCollectionView != null) unitCollectionView.CurrentChanging += Units_CurrentChanging;
        }

        private void Units_CurrentChanging(object sender, CurrentChangingEventArgs e)
        {
            if (!e.IsCancelable || (!relatedDirty && !relatedBusy && !unitSaving)) return;
            e.Cancel = true;
            if (relatedDirty)
                AlertMsg.Show("Zapisz kancelarie powiązane albo kliknij Odśwież i odrzuć zmiany przed wybraniem innej jednostki.");
        }

        private void JednostkiDataForm_CurrentItemChanged(object sender, EventArgs e)
        {
            AttachUnitNavigationGuard();
            LoadRelatedOffices(false);
        }

        private void JednostkiDataForm_BeginningEdit(object sender, CancelEventArgs e)
        {
            if (relatedDirty || relatedBusy || unitSaving)
            {
                e.Cancel = true;
                if (relatedDirty) AlertMsg.Show("Najpierw zapisz kancelarie powiązane albo odrzuć ich zmiany przyciskiem Odśwież.");
                return;
            }
            unitEditing = true;
            UpdateRelatedEditorState();
        }

        private void JednostkiDataForm_AddingNewItem(object sender, Telerik.Windows.Controls.Data.DataForm.AddingNewItemEventArgs e)
        {
            if (relatedDirty || relatedBusy || unitSaving)
            {
                e.Cancel = true;
                if (relatedDirty) AlertMsg.Show("Najpierw zapisz kancelarie powiązane albo odrzuć ich zmiany przyciskiem Odśwież.");
            }
        }

        private void RelatedOfficeChoices_Loaded(object sender, RoutedEventArgs e)
        {
            var choices = ((RadComboBox)sender).ItemsSource as ObservableCollection<typSlownikFilter>;
            if (relatedOfficeChoices != choices)
            {
                if (relatedOfficeChoices != null) relatedOfficeChoices.CollectionChanged -= RelatedOfficeChoices_Changed;
                relatedOfficeChoices = choices;
                if (relatedOfficeChoices != null) relatedOfficeChoices.CollectionChanged += RelatedOfficeChoices_Changed;
            }
            RefreshRelatedOfficeNames();
        }

        private void RelatedOfficeChoices_Changed(object sender, NotifyCollectionChangedEventArgs e)
        {
            RefreshRelatedOfficeNames();
        }

        private void RefreshRelatedOfficeNames()
        {
            foreach (var row in RelatedEditor.Rows)
            {
                var choice = relatedOfficeChoices == null ? null : relatedOfficeChoices.FirstOrDefault(c => c.Numer == row.Id);
                row.Name = choice == null ? "Kancelaria Wiena ID " + row.Id + " (poza aktualną listą)" : choice.Nazwa;
            }
        }

        private void LoadRelatedOffices(bool force)
        {
            JednostkaWindykacji unit = JednostkiDataForm.CurrentItem as JednostkaWindykacji;
            if (unitSaving || relatedDirty || relatedBusy) return;
            int unitId = unit == null ? 0 : unit.Id;
            if (!force && relatedLoaded && relatedUnitId == unitId) { UpdateRelatedEditorState(); return; }
            int version = ++relatedRequestVersion;
            relatedUnitId = unitId;
            relatedPrimaryId = unit == null ? 0 : unit.WienaFirmaId.GetValueOrDefault();
            relatedLoaded = false;
            originalRelatedIds = new int[0];
            RelatedEditor.Rows.Clear();
            RelatedEditor.SelectedRow = null;
            RelatedEditor.SelectedOffice = null;
            if (unit == null || unit.Id <= 0 || unit.TypJednostki != 1 || relatedPrimaryId <= 0 ||
                unit.EntityState != System.ServiceModel.DomainServices.Client.EntityState.Unmodified)
            {
                RelatedEditor.Status = "Najpierw zapisz jednostkę i wybierz jej kancelarię w Wienie. Powiązania zapisuje się osobnym przyciskiem.";
                UpdateRelatedEditorState();
                return;
            }
            relatedBusy = true;
            RelatedEditor.Status = "Odczyt kancelarii powiązanych...";
            UpdateRelatedEditorState();
            try
            {
                new LexEnaMeritumDomainContext().GetBillingRelatedOffices(unitId, result =>
                {
                    if (version != relatedRequestVersion)
                    {
                        if (result.HasError) result.MarkErrorAsHandled();
                        return;
                    }
                    relatedBusy = false;
                    try
                    {
                        if (result.HasError) { result.MarkErrorAsHandled(); throw result.Error; }
                        SetRelatedOffices(ReadRelatedIds(result.Value));
                        RelatedEditor.Status = "Powiązania zapisuje się osobnym przyciskiem. Służą wyłącznie do rozpoznawania historii dłużnika.";
                    }
                    catch (Exception ex)
                    {
                        relatedLoaded = false;
                        RelatedEditor.Status = "Nie odczytano powiązań. Kliknij Odśwież. " + ex.Message;
                    }
                    UpdateRelatedEditorState();
                }, null);
            }
            catch (Exception ex)
            {
                relatedBusy = false;
                RelatedEditor.Status = "Nie odczytano powiązań. Kliknij Odśwież. " + ex.Message;
                UpdateRelatedEditorState();
            }
        }

        private static int[] ReadRelatedIds(string xml)
        {
            if (String.IsNullOrWhiteSpace(xml) || xml.StartsWith("Błąd", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(String.IsNullOrWhiteSpace(xml) ? "Brak odpowiedzi z serwera." : xml);
            var ids = (int[])ToXMLSerializers.XmlDeserializeFromString(xml, typeof(int[]));
            if (ids == null || ids.Any(id => id <= 0) || ids.Distinct().Count() != ids.Length)
                throw new InvalidOperationException("Nieprawidłowa lista kancelarii powiązanych.");
            return ids.OrderBy(id => id).ToArray();
        }

        private void SetRelatedOffices(int[] ids)
        {
            originalRelatedIds = ids.ToArray();
            RelatedEditor.Rows.Clear();
            foreach (int id in ids) RelatedEditor.Rows.Add(new RelatedWienaOfficeRow { Id = id });
            RelatedEditor.SelectedRow = null;
            RelatedEditor.SelectedOffice = null;
            RefreshRelatedOfficeNames();
            relatedLoaded = true;
            relatedDirty = false;
        }

        private void UpdateRelatedEditorState()
        {
            var unit = JednostkiDataForm.CurrentItem as JednostkaWindykacji;
            bool savedUnit = unit != null && unit.Id > 0 && unit.Id == relatedUnitId && unit.TypJednostki == 1 &&
                unit.WienaFirmaId.GetValueOrDefault() > 0 &&
                unit.EntityState == System.ServiceModel.DomainServices.Client.EntityState.Unmodified;
            bool available = savedUnit && !unitEditing && !unitSaving && !relatedBusy;
            RelatedEditor.CanEdit = available && relatedLoaded;
            RelatedEditor.CanSave = RelatedEditor.CanEdit && relatedDirty;
            RelatedEditor.CanReload = available;
            if (unitEditing || unitSaving)
                RelatedEditor.Status = "Zakończ i zapisz edycję jednostki, aby zmieniać kancelarie powiązane.";
            JednostkiDataForm.IsEnabled = symbolsLoaded && !relatedBusy && !unitSaving;
            JednostkiWindykacjiGridView.IsEnabled = !relatedBusy && !unitSaving && !relatedDirty;
            RelatedEditor.NotifyStateChanged();
        }

        private void RelatedOfficesChanged()
        {
            relatedDirty = !originalRelatedIds.SequenceEqual(RelatedEditor.Rows.Select(r => r.Id).OrderBy(id => id));
            RelatedEditor.Status = relatedDirty
                ? "Niezapisane zmiany. Kliknij Zapisz kancelarie powiązane lub Odśwież, aby je odrzucić."
                : "Lista kancelarii powiązanych jest zapisana.";
            UpdateRelatedEditorState();
        }

        private void AddRelatedOffice_Click(object sender, RoutedEventArgs e)
        {
            if (!RelatedEditor.CanEdit) return;
            var choice = RelatedEditor.SelectedOffice;
            if (choice == null || choice.Numer <= 0) { AlertMsg.Show("Wybierz kancelarię z listy."); return; }
            if (choice.Numer == relatedPrimaryId)
            { AlertMsg.Show("Kancelaria w Wienie nie może być równocześnie kancelarią powiązaną tej jednostki."); return; }
            if (RelatedEditor.Rows.Any(r => r.Id == choice.Numer))
            { AlertMsg.Show("Ta kancelaria znajduje się już na liście powiązanych."); return; }
            RelatedEditor.Rows.Add(new RelatedWienaOfficeRow { Id = choice.Numer, Name = choice.Nazwa });
            RelatedOfficesChanged();
        }

        private void RemoveRelatedOffice_Click(object sender, RoutedEventArgs e)
        {
            if (!RelatedEditor.CanEdit) return;
            if (RelatedEditor.SelectedRow == null) { AlertMsg.Show("Zaznacz kancelarię w tabeli powiązanych."); return; }
            RelatedEditor.Rows.Remove(RelatedEditor.SelectedRow);
            RelatedEditor.SelectedRow = null;
            RelatedOfficesChanged();
        }

        private void SaveRelatedOffices_Click(object sender, RoutedEventArgs e)
        {
            if (!RelatedEditor.CanSave) return;
            int unitId = relatedUnitId;
            int version = ++relatedRequestVersion;
            int[] ids = RelatedEditor.Rows.Select(r => r.Id).OrderBy(id => id).ToArray();
            relatedBusy = true;
            RelatedEditor.Status = "Zapisywanie kancelarii powiązanych...";
            UpdateRelatedEditorState();
            try
            {
                new LexEnaMeritumDomainContext().SaveBillingRelatedOffices(unitId, relatedPrimaryId, originalRelatedIds, ids, result =>
                {
                    if (version != relatedRequestVersion)
                    {
                        if (result.HasError) result.MarkErrorAsHandled();
                        return;
                    }
                    relatedBusy = false;
                    try
                    {
                        if (result.HasError) { result.MarkErrorAsHandled(); throw result.Error; }
                        SetRelatedOffices(ReadRelatedIds(result.Value));
                        RelatedEditor.Status = "Kancelarie powiązane zostały zapisane. Nowa konfiguracja będzie użyta przy proponowaniu podziału.";
                    }
                    catch (Exception ex)
                    {
                        RelatedEditor.Status = "Nie potwierdzono zapisu powiązań. " + ex.Message + " Odśwież listę, aby sprawdzić zapisany stan.";
                    }
                    UpdateRelatedEditorState();
                }, null);
            }
            catch (Exception ex)
            {
                relatedBusy = false;
                RelatedEditor.Status = "Nie potwierdzono zapisu powiązań. " + ex.Message + " Odśwież listę, aby sprawdzić zapisany stan.";
                UpdateRelatedEditorState();
            }
        }

        private void ReloadRelatedOffices_Click(object sender, RoutedEventArgs e)
        {
            if (!RelatedEditor.CanReload) return;
            if (!relatedDirty) { LoadRelatedOffices(true); return; }
            int unitId = relatedUnitId;
            RadWindow.Confirm(new DialogParameters
            {
                Header = "Kancelarie powiązane", Content = "Odrzucić niezapisane zmiany i odczytać powiązania z serwera?",
                OkButtonContent = "Odrzuć i odśwież", CancelButtonContent = "Zachowaj zmiany",
                Closed = (dialog, args) =>
                {
                    if (args.DialogResult != true || unitId != relatedUnitId || relatedBusy) return;
                    relatedDirty = false;
                    LoadRelatedOffices(true);
                }
            });
        }

        private void RetrySymbols_Click(object sender, RoutedEventArgs e)
        {
            if (!symbolsLoaded && !symbolsLoading) LoadSymbols();
        }

        private void LoadSymbols()
        {
            symbolsLoading = true;
            JednostkiDataForm.IsEnabled = false;
            RetrySymbolsButton.Visibility = Visibility.Collapsed;
            SymbolLoadStatus.Text = "Odczyt symboli spraw z Wieny...";
            try
            {
                new LexEnaMeritumDomainContext().GetBillingDistributionSymbols(LexEnaKonfiguracja.Firma, result =>
                {
                    if (result.HasError)
                    {
                        result.MarkErrorAsHandled();
                        SymbolLoadFailed(result.Error.Message);
                        return;
                    }
                    try
                    {
                        if (String.IsNullOrWhiteSpace(result.Value) || result.Value.StartsWith("Błąd", StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException(String.IsNullOrWhiteSpace(result.Value) ? "Brak odpowiedzi z serwera." : result.Value);
                        var values = (BillingDistributionSymbol[])ToXMLSerializers.XmlDeserializeFromString(result.Value, typeof(BillingDistributionSymbol[]));
                        if (values == null) throw new InvalidOperationException("Nieprawidłowy słownik symboli.");
                        var source = (WienaDistributionSymbolList)Resources["WienaDistributionSymbols"];
                        source.Clear();
                        source.Add(new BillingDistributionSymbol { Symbol = String.Empty, DisplayName = "Brak symbolu" });
                        foreach (var value in values) source.Add(value);
                        symbolsLoading = false;
                        symbolsLoaded = true;
                        SymbolLoadStatus.Text = values.Length == 0
                            ? "W Wienie nie znaleziono symboli dla tej firmy. Przed dekretacją uzupełnij tabelę symbol w Wienie i ponownie otwórz konfigurację."
                            : "Symbole pobrano z Wieny. Wybierz kancelarię i kliknij Edytuj, aby zmienić symbol.";
                        // Create the unit editor only after its lookup is complete.
                        // Binding an empty lookup first could clear an existing value.
                        JednostkiDataForm.IsEnabled = true;
                        JednostkiWindykacjidds.Load();
                    }
                    catch (Exception ex) { SymbolLoadFailed(ex.Message); }
                }, null);
            }
            catch (Exception ex) { SymbolLoadFailed(ex.Message); }
        }

        private void SymbolLoadFailed(string message)
        {
            symbolsLoading = false;
            symbolsLoaded = false;
            JednostkiDataForm.IsEnabled = false;
            SymbolLoadStatus.Text = "Nie można pobrać symboli spraw z Wieny. " + message;
            RetrySymbolsButton.Visibility = Visibility.Visible;
        }

        private void WienaSymbolField_Loaded(object sender, RoutedEventArgs e)
        {
            symbolField = (DataFormComboBoxField)sender;
            RadComboBox editor = GetSymbolEditor();
            if (editor == null) return;
            editor.IsEditable = false;
            // Use an explicit empty option; no selection may mean an obsolete stored
            // symbol and must not silently clear that value when opening the form.
            editor.ClearSelectionButtonVisibility = Visibility.Collapsed;
        }

        private RadComboBox GetSymbolEditor()
        {
            if (symbolField == null) return null;
            return symbolField.Content as RadComboBox ?? symbolField.ChildrenOfType<RadComboBox>().FirstOrDefault();
        }

        private void WienaKancelariaField_Loaded(object sender, RoutedEventArgs e)
        {
            DataFormComboBoxField field = (DataFormComboBoxField)sender;
            RadComboBox editor = field.Content as RadComboBox;
            if (editor == null) editor = field.ChildrenOfType<RadComboBox>().FirstOrDefault();
            if (editor != null)
            {
                editor.ClearSelectionButtonVisibility = Visibility.Visible;
                editor.ClearSelectionButtonContent = "Brak powiązania";
            }
        }

        private void JednostkiDataForm_EditEnding(object sender, Telerik.Windows.Controls.Data.DataForm.EditEndingEventArgs e)
        {
            if (e.EditAction != Telerik.Windows.Controls.Data.DataForm.EditAction.Commit) return;
            JednostkaWindykacji item = JednostkiDataForm.CurrentItem as JednostkaWindykacji;
            if (item != null)
            {
                if (!symbolsLoaded)
                {
                    e.Cancel = true;
                    AlertMsg.Show("Najpierw pobierz listę symboli spraw z Wieny.");
                    return;
                }
                RadComboBox editor = GetSymbolEditor();
                var selected = editor == null || symbolField.DataContext != item ? null : editor.SelectedItem as BillingDistributionSymbol;
                // OneWay protects unknown stored symbols during template creation.
                // Copy only an explicit selection on Commit; Cancel leaves the entity alone.
                string designation = selected == null ? item.SymbolSprawWiena : selected.Symbol;
                designation = String.IsNullOrWhiteSpace(designation) ? null : designation.Trim();
                var choices = (WienaDistributionSymbolList)Resources["WienaDistributionSymbols"];
                var matching = designation == null ? null : choices.FirstOrDefault(s => String.Equals(s.Symbol, designation, StringComparison.OrdinalIgnoreCase));
                if (designation != null && matching == null)
                {
                    e.Cancel = true;
                    AlertMsg.Show("Zapisany symbol nie występuje na aktualnej liście Wieny. Wybierz symbol z listy albo „Brak symbolu”.");
                    return;
                }
                item.SymbolSprawWiena = matching == null ? null : matching.Symbol;
            }
            if (item != null && item.UczestniczyWPrzydziale &&
                (item.TypJednostki != 1 || !item.WienaFirmaId.HasValue || item.WienaFirmaId.Value <= 0))
            {
                e.Cancel = true;
                AlertMsg.Show("Udział w przydziale wymaga zewnętrznej kancelarii prawnej i powiązania z kancelarią w Wienie.");
            }
        }

        private void JednostkiWindykacjidds_SubmittedChanges(object sender,
            Telerik.Windows.Controls.DomainServices.DomainServiceSubmittedChangesEventArgs e)
        {
            unitSaving = false;
            unitEditing = false;
            if (e.HasError)
            {
                e.MarkErrorAsHandled();
                ErrorWindow.CreateNew(e.Error, "Nie zapisano konfiguracji jednostki.");
                RelatedEditor.Status = "Nie zapisano jednostki. Zakończ jej zapis przed zmianą kancelarii powiązanych.";
            }
            else LoadRelatedOffices(true);
            UpdateRelatedEditorState();
        }

        private void JednostkiDataForm_DeletedItem(object sender, Telerik.Windows.Controls.Data.DataForm.ItemDeletedEventArgs e)
        {

        }

        private void JednostkiDataForm_DeletingItem(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (relatedDirty || relatedBusy || unitSaving)
            {
                e.Cancel = true;
                if (relatedDirty) AlertMsg.Show("Najpierw zapisz kancelarie powiązane albo odrzuć ich zmiany przyciskiem Odśwież.");
                return;
            }
            DialogParameters dlgparm = new DialogParameters();
            dlgparm.CancelButtonContent = "Nie";
            dlgparm.Content = "Czy na pewno chcesz usunąć tę jednostkę ?";
            dlgparm.Header = "Potwierdź";
            dlgparm.Closed = confdluwndClose;
            RadWindow.Confirm(dlgparm);
            e.Cancel = true;
        }

        private void confdluwndClose(object sender, WindowClosedEventArgs e)
        {
            if ((sender as RadWindow).DialogResult == true)
            {
                DataItemCollection itemsToDel = (DataItemCollection)this.JednostkiDataForm.ItemsSource;//  as IList<DaneDluznika>;
                itemsToDel.Remove(this.JednostkiDataForm.CurrentItem as KontoEPU);

                this.JednostkiWindykacjidds.SubmitChanges();
            }
        }

        private void JednostkiDataForm_EditEnded(object sender, Telerik.Windows.Controls.Data.DataForm.EditEndedEventArgs e)
        {
            unitEditing = false;
            if (e.EditAction == Telerik.Windows.Controls.Data.DataForm.EditAction.Commit)
            {
                if (JednostkiWindykacjidds.DomainContext.HasChanges)
                {
                    unitSaving = true;
                    UpdateRelatedEditorState();
                    try { this.JednostkiWindykacjidds.SubmitChanges(); }
                    catch (Exception ex)
                    {
                        unitSaving = false;
                        UpdateRelatedEditorState();
                        ErrorWindow.CreateNew(ex, "Nie zapisano konfiguracji jednostki.");
                    }
                }
                else { LoadRelatedOffices(true); UpdateRelatedEditorState(); }
            }
            else Dispatcher.BeginInvoke(() => { LoadRelatedOffices(true); UpdateRelatedEditorState(); });
        }

       

        private void KontaEPUDataForm_AddedNewItem(object sender, Telerik.Windows.Controls.Data.DataForm.AddedNewItemEventArgs e)
        {
            this.JednostkiWindykacjidds.SubmitChanges(); 
        }

        private void JednostkiDataForm_AddedNewItem(object sender, Telerik.Windows.Controls.Data.DataForm.AddedNewItemEventArgs e)
        {
            JednostkaWindykacji newitem;
            newitem = (JednostkaWindykacji)e.NewItem;
            newitem.TypJednostki = 1;
            newitem.UczestniczyWPrzydziale = false;
            newitem.WienaFirmaId = null;
            newitem.SymbolSprawWiena = null;
            unitEditing = true;
            UpdateRelatedEditorState();
            
        }

     
      



    }

    public sealed class WienaDistributionSymbolList : ObservableCollection<BillingDistributionSymbol>
    {
    }

    public sealed class RelatedWienaOfficeRow : INotifyPropertyChanged
    {
        private string name;
        public int Id { get; set; }
        public string Name
        {
            get { return name; }
            set { name = value; if (PropertyChanged != null) PropertyChanged(this, new PropertyChangedEventArgs("Name")); }
        }
        public event PropertyChangedEventHandler PropertyChanged;
    }

    public sealed class WienaRelatedOfficeEditor : INotifyPropertyChanged
    {
        private string status = "Wybierz zapisaną jednostkę, aby odczytać kancelarie powiązane.";
        private typSlownikFilter selectedOffice;
        private RelatedWienaOfficeRow selectedRow;
        public WienaRelatedOfficeEditor() { Rows = new ObservableCollection<RelatedWienaOfficeRow>(); }
        public ObservableCollection<RelatedWienaOfficeRow> Rows { get; private set; }
        public bool CanEdit { get; set; }
        public bool CanSave { get; set; }
        public bool CanReload { get; set; }
        public string Status
        {
            get { return status; }
            set { status = value; RaisePropertyChanged("Status"); }
        }
        public typSlownikFilter SelectedOffice
        {
            get { return selectedOffice; }
            set { selectedOffice = value; RaisePropertyChanged("SelectedOffice"); }
        }
        public RelatedWienaOfficeRow SelectedRow
        {
            get { return selectedRow; }
            set { selectedRow = value; RaisePropertyChanged("SelectedRow"); }
        }
        public void NotifyStateChanged()
        {
            RaisePropertyChanged("CanEdit"); RaisePropertyChanged("CanSave"); RaisePropertyChanged("CanReload");
        }
        private void RaisePropertyChanged(string property)
        {
            if (PropertyChanged != null) PropertyChanged(this, new PropertyChangedEventArgs(property));
        }
        public event PropertyChangedEventHandler PropertyChanged;
    }
}
