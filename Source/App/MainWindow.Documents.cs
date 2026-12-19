using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;

namespace StaffMap
{
    public partial class MainWindow
    {
        private static readonly string AppTitle = "Staff Map " +
            typeof(MainWindow).Assembly.GetName().Version.ToString(3);
        internal OrganizationDocument Document { get; private set; }
        internal bool DocumentDirty { get; private set; }
        internal Func<MessageBoxResult> ConfirmSaveChanges;
        private OrganizationFile documentFile;
        private OrganizationFile recoveryFile;
        private string recoveryDirectory;
        private bool confirmingClose;

        private void InitializeDocuments(bool useRecovery)
        {
            if (useRecovery)
                recoveryDirectory = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "StaffMap", "Recovery");
            Closing += Document_Closing;
            UpdateDocumentCommands();
            if (oRecoverProjectMenu.IsEnabled) oRecoveryNotice.Visibility = Visibility.Visible;
        }

        private void UpdateDocumentCommands()
        {
            UpdateAuthoringCommands();
            UpdateViewCommands();
            bool hasDocument = Document != null;
            oExportCsvMenu.IsEnabled = oCompareMenu.IsEnabled = hasDocument;
            oExportCsvMenu.Visibility = oCompareMenu.Visibility = hasDocument ?
                Visibility.Visible : Visibility.Collapsed;
            oSaveProjectMenu.IsEnabled = oSaveProjectAsMenu.IsEnabled = hasDocument;

            bool groups = OrganizationRefresh.CanRefresh(Document, DirectoryRefreshScope.Groups);
            bool users = OrganizationRefresh.CanRefresh(Document, DirectoryRefreshScope.Users);
            oRefreshAllGroups.Visibility = groups ? Visibility.Visible : Visibility.Collapsed;
            oRefreshAllUsers.Visibility = users ? Visibility.Visible : Visibility.Collapsed;
            oRefreshDirectoryMenu.IsEnabled = groups || users;
            oRefreshData.Visibility = oRefreshDirectoryMenu.Visibility =
                oRefreshDirectoryMenu.IsEnabled ? Visibility.Visible : Visibility.Collapsed;

            oRecoverProjectMenu.IsEnabled = HasRecoveryProject();
            if (!hasDocument)
            {
                Title = AppTitle;
                return;
            }
            string projectTitle = documentFile == null ? Document.DisplayText("Department", Document.Name) :
                Path.GetFileName(documentFile.Path);
            Title = projectTitle + (DocumentDirty ? " *" : "") + " - " + AppTitle;
        }

        private bool HasRecoveryProject()
        {
            try
            {
                return Directory.Exists(recoveryDirectory) &&
                    Directory.EnumerateFiles(recoveryDirectory).Any(IsRecoveryProject);
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            {
                Trace.WriteLine(exception);
                return false;
            }
        }

        private bool IsRecoveryProject(string path) => recoveryDirectory != null &&
            (path.EndsWith(".staffmap", StringComparison.OrdinalIgnoreCase) ||
             path.EndsWith(".staffmap.bak", StringComparison.OrdinalIgnoreCase)) &&
            string.Equals(Path.GetDirectoryName(path), Path.GetFullPath(recoveryDirectory),
                StringComparison.OrdinalIgnoreCase);

        private async Task<bool> CanReplaceDocumentAsync()
        {
            if (!DocumentDirty) return true;
            var answer = ConfirmSaveChanges?.Invoke() ?? MessageBox.Show(this,
                "Save changes to this organization before continuing?", "Save Organization",
                MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            return answer == MessageBoxResult.No ||
                (answer == MessageBoxResult.Yes && await SaveDocumentAsync());
        }

        private async void Document_Closing(object sender, CancelEventArgs e)
        {
            if (bBusy || confirmingClose)
            {
                e.Cancel = true;
                return;
            }
            if (!DocumentDirty) return;
            e.Cancel = true;
            confirmingClose = true;
            bool close = await CanReplaceDocumentAsync();
            confirmingClose = false;
            if (!close) return;
            DocumentDirty = false;
            await Dispatcher.InvokeAsync(new Action(Close));
        }

        private void ReleaseDocumentFiles()
        {
            documentFile?.Dispose();
            documentFile = null;
            DiscardRecovery();
        }

        private void DiscardRecovery()
        {
            if (recoveryFile == null) return;
            try { recoveryFile.DeleteRecovery(); }
            catch (Exception exception) { Trace.WriteLine(exception); }
            finally
            {
                recoveryFile.Dispose();
                recoveryFile = null;
            }
        }

        private async Task WriteRecoveryAsync(byte[] snapshot)
        {
            if (recoveryDirectory == null) return;
            try
            {
                await Task.Run(() =>
                {
                    Directory.CreateDirectory(recoveryDirectory);
                    if (recoveryFile == null)
                        recoveryFile = OrganizationFile.Create(Path.Combine(recoveryDirectory,
                            Guid.NewGuid().ToString("N") + ".staffmap"));
                    recoveryFile.SaveSnapshot(snapshot);
                });
            }
            catch (Exception exception)
            {
                Trace.WriteLine(exception);
                oStatusText.Text = "Recovery could not be saved. Save the project to protect your work.";
            }
        }

        private Task SetDocumentAsync(OrganizationDocument document, OrganizationFile file,
            OrgLevelConstruction.OrgLevel organization, string status, byte[] recoverySnapshot = null,
            bool recovered = false)
        {
            ShowOrganization(organization, false);

            // Commit ownership only after the new chart can be displayed successfully.
            ReleaseDocumentFiles();
            if (recovered) recoveryFile = file;
            else documentFile = file;
            oSavedViews.SelectedIndex = -1;
            oViewName.Clear();
            ResetEditHistory(dirty: documentFile == null);
            return FinishDocumentChangeAsync(document, status, recoverySnapshot);
        }

        private async Task FinishDocumentChangeAsync(OrganizationDocument document, string status,
            byte[] recoverySnapshot)
        {
            Document = document;
            DocumentDirty = editRevision != savedEditRevision;
            UpdateEditCommands();
            _ = RefreshPresenceAsync();
            oStatusText.Text = status;
            if (!DocumentDirty) DiscardRecovery();
            else if (recoverySnapshot != null) await WriteRecoveryAsync(recoverySnapshot);
            UpdateDocumentCommands();
        }

        private void ShowOrganization(OrgLevelConstruction.OrgLevel organization,
            bool refresh, bool preserveView = false, bool reuseCards = false)
        {
            var previousOrganization = oActiveOrgLevel;
            var previousLayout = SelectedLayout;
            Guid? previousPosition = focusedPositionId;
            var previousPath = focusPath.ToArray();
            int previousLevelIndex = oVisibleLevels.SelectedIndex;
            string previousSearch = oSearch.Text;
            string previousCompany = filterCompany;
            string previousSite = filterSite;
            var previousFilters = new Dictionary<string, string>(customFilters, StringComparer.OrdinalIgnoreCase);
            int previousOccupancy = filterOccupancy;
            bool previousDottedLines = oShowDottedLines.IsChecked == true;
            double zoom = oSlider.Value;
            double horizontal = oScrollViewer.HorizontalOffset;
            double vertical = oScrollViewer.VerticalOffset;
            var previousBounds = System.Windows.Media.VisualTreeHelper.GetDescendantBounds(oCanvas);
            bool restoreViewport = preserveView && previousOrganization != null && !previousBounds.IsEmpty;
            if (restoreViewport)
            {
                horizontal = horizontal / zoom - previousBounds.Left;
                vertical = vertical / zoom - previousBounds.Top;
            }
            try
            {
                if (!refresh) focusedPositionId = null;
                RestoreFocusPath(organization, refresh ?
                    previousPath.Where(level => !level.IsVirtualRoot).Select(level => level.DocumentId) :
                    Array.Empty<Guid>());
                ConfigureFilters(organization, !refresh);
                if (!refresh) oSearch.Clear();
                UpdateSearch();
                ConfigureLevels(refresh ? previousLevelIndex : 1);
                if (!refresh && oAutoLayout.IsChecked == true) SelectLayout(AutomaticLayout);
                RenderLayout(SelectedLayout, !restoreViewport, default, reuseCards);
                if (restoreViewport)
                {
                    oSlider.Value = zoom;
                    oCanvas.UpdateLayout();
                    RestoreViewport(horizontal, vertical, zoom);
                }
                RefreshFocusHistory(reset: !refresh);
            }
            catch
            {
                oActiveOrgLevel = previousOrganization;
                if (previousLayout != SelectedLayout) SelectLayout(previousLayout.ToString());
                focusedPositionId = previousPosition;
                focusPath.Clear();
                focusPath.AddRange(previousPath);
                filterCompany = previousCompany;
                filterSite = previousSite;
                customFilters = previousFilters;
                filterOccupancy = previousOccupancy;
                configuringViews = true;
                oShowDottedLines.IsChecked = previousDottedLines;
                configuringViews = false;
                if (previousPath.Length > 0) ConfigureFilters(previousPath[0], false);
                oSearch.Text = previousSearch;
                UpdateSearch();
                if (oActiveOrgLevel != null)
                {
                    ConfigureLevels(previousLevelIndex);
                    GenerateLayout();
                }
                else
                {
                    ConfigureCustomFields(null, Array.Empty<UserStruct>());
                    oCanvas.Children.Clear();
                    oStartScreen.Visibility = Visibility.Visible;
                }
                throw;
            }
        }

        private async void NewProject_Click(object sender, RoutedEventArgs e)
        {
            if (await NewDocumentAsync()) oBuildTab.IsSelected = true;
        }

        internal async Task<bool> NewDocumentAsync()
        {
            if (bBusy || !await CanReplaceDocumentAsync()) return false;
            SetBusy(true, "Creating organization...");
            try
            {
                var document = OrganizationDocument.Create();
                await SetDocumentAsync(document, null, document.ToChart(),
                    "Use Build to name containers and add people or vacancies. Save to keep your work.",
                    OrganizationFile.Serialize(document));
                return true;
            }
            catch (Exception exception)
            {
                ShowError("The organization could not be created. The current project is unchanged.", exception);
                return false;
            }
            finally { SetBusy(false); }
        }

        private async void OpenProject_Click(object sender, RoutedEventArgs e)
        {
            if (bBusy) return;
            bool recover = sender == oRecoverProjectMenu;
            string path = PromptOpenFile(recover ? "Recover Organization" : "Open Organization",
                "Staff Map Projects (*.staffmap;*.staffmap.bak)|*.staffmap;*.staffmap.bak|All Files (*.*)|*.*",
                recover ? recoveryDirectory : "");
            if (path != null) await OpenDocumentAsync(path, recover);
        }

        private string PromptOpenFile(string title, string filter, string initialDirectory = "")
        {
            var dialog = new OpenFileDialog { Title = title, Filter = filter, InitialDirectory = initialDirectory };
            return dialog.ShowDialog(this) == true ? dialog.FileName : null;
        }

        private string PromptSaveFile(string title, string filter, string extension, string fileName = null)
        {
            var dialog = new SaveFileDialog
            {
                Title = title, Filter = filter, DefaultExt = extension, FileName = fileName ?? "StaffMap" + extension
            };
            return dialog.ShowDialog(this) == true ? dialog.FileName : null;
        }

        private bool IsCurrentProject(string fullPath) =>
            string.Equals(fullPath, documentFile?.Path, StringComparison.OrdinalIgnoreCase);

        internal async Task<bool> OpenDocumentAsync(string path, bool recover = false)
        {
            if (bBusy) return false;
            OrganizationFile opened = null;
            SetBusy(true, "Opening organization...");
            try
            {
                string fullPath = Path.GetFullPath(path);
                if (IsCurrentProject(fullPath))
                {
                    oStatusText.Text = "This project is already open.";
                    return true;
                }
                recover = recover && IsRecoveryProject(fullPath);
                var (document, organization) = await Task.Run(() =>
                {
                    opened = OrganizationFile.Open(fullPath, out var loaded, recover);

                    // A compact project can expand beyond the file limit when serialized with all defaults.
                    OrganizationFile.Serialize(loaded);
                    return (loaded, loaded.ToChart());
                });

                // Keep the current document and its recovery file until loading and the save decision both succeed.
                SetBusy(false);
                if (!await CanReplaceDocumentAsync()) return false;
                SetBusy(true, "Opening organization...");
                await SetDocumentAsync(document, opened, organization, recover ?
                    "Organization recovered. Use Save As to keep the project." : "Project opened.", recovered: recover);
                opened = null;
                return true;
            }
            catch (Exception exception)
            {
                ShowError("The project could not be opened. The current organization is unchanged.", exception);
                return false;
            }
            finally
            {
                opened?.Dispose();
                SetBusy(false);
            }
        }

        private async void SaveProject_Click(object sender, RoutedEventArgs e)
        {
            await SaveDocumentAsync(sender == oSaveProjectAsMenu);
        }

        internal async Task<bool> SaveDocumentAsync(bool saveAs = false, string path = null)
        {
            if (bBusy || Document == null) return false;
            OrganizationFile destination = null;
            try
            {
                if (path == null && (saveAs || documentFile == null))
                {
                    path = PromptSaveFile("Save Organization", "Staff Map Project (*.staffmap)|*.staffmap",
                        ".staffmap", documentFile?.Path);
                    if (path == null) return false;
                }
                path = Path.GetFullPath(path ?? documentFile.Path);
                SetBusy(true, "Saving organization...");
                await Task.Run(() =>
                {
                    destination = IsCurrentProject(path) ? documentFile : OrganizationFile.Create(path);
                    destination.Save(Document);
                });
                if (destination != documentFile) documentFile?.Dispose();
                documentFile = destination;
                destination = null;
                DocumentDirty = false;
                savedEditRevision = editRevision;
                DiscardRecovery();
                UpdateDocumentCommands();
                oStatusText.Text = "Project saved.";
                return true;
            }
            catch (Exception exception)
            {
                Trace.WriteLine(exception);
                oStatusText.Text = "The project could not be saved. " + exception.Message;
                return false;
            }
            finally
            {
                if (destination != documentFile) destination?.Dispose();
                SetBusy(false);
            }
        }

        private async void ImportProject_Click(object sender, RoutedEventArgs e)
        {
            if (bBusy) return;
            await ImportFromDirectoryAsync();
        }
    }
}
