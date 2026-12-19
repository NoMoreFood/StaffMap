using System;
using System.Collections.Generic;
using System.Configuration;
using System.Threading.Tasks;
using System.Windows;

namespace StaffMap
{
    public partial class MainWindow
    {
        internal Func<OrganizationDocument, DirectoryRefreshScope, Guid?, OrganizationDocument> ReadDirectoryChanges =
            OrganizationRefresh.ReadDirectory;

        private async void DirectorySettings_Click(object sender, RoutedEventArgs e)
        {
            if (bBusy) return;
            bool saved = false;
            try
            {
                var settings = new DirectoryConfiguration(AppDomain.CurrentDomain.SetupInformation.ConfigurationFile);
                var editor = new DirectorySettingsDialog(settings) { Owner = this };
                if (editor.ShowDialog() != true) return;
                saved = true;
                await ApplyDirectorySettingsAsync();
            }
            catch (Exception error)
            {
                ShowError(saved ? "Attribute Map saved, but the chart could not be refreshed." :
                    "Attribute Map could not be opened.", error);
            }
        }

        internal async Task ApplyDirectorySettingsAsync()
        {
            // Invalidate the group list and redraw from the in-memory project without changing its edit history.
            directoryDiscovery = null;
            oDirectoryStatus.Text = "Use Import From AD to check the updated settings.";
            SetBusy(true, "Applying Attribute Map...");
            try
            {
                ConfigurationManager.RefreshSection("appSettings");
                if (Document != null)
                {
                    var chart = await Task.Run(() => Document.ToChart());
                    RestoreCollapsedDepartments(chart);
                    ShowOrganization(chart, refresh: true, preserveView: true);
                    UpdateDocumentCommands();
                    _ = RefreshPresenceAsync();
                }
                oStatusText.Text = "Attribute Map saved. Import or review AD updates to collect directory changes.";
            }
            finally { SetBusy(false); }
        }

        private async void RefreshDirectory_Click(object sender, RoutedEventArgs e)
        {
            var scope = sender == oRefreshAllGroups ? DirectoryRefreshScope.Groups :
                sender == oRefreshAllUsers ? DirectoryRefreshScope.Users : DirectoryRefreshScope.All;
            await RefreshDirectoryAsync(scope);
        }

        internal async Task<bool> RefreshDirectoryAsync(DirectoryRefreshScope scope = DirectoryRefreshScope.All,
            Guid? targetId = null)
        {
            if (bBusy || !OrganizationRefresh.CanRefresh(Document, scope, targetId)) return false;
            var source = Document;
            OrganizationRefresh review;
            SetBusy(true, "Reading current Active Directory data...");
            try
            {
                review = await Task.Run(() =>
                    new OrganizationRefresh(source, ReadDirectoryChanges(source, scope, targetId), scope, targetId));
            }
            catch (Exception exception)
            {
                ShowError("Active Directory could not be refreshed. The project is unchanged.", exception);
                return false;
            }
            finally { SetBusy(false); }
            if (bClosing || !ReferenceEquals(Document, source)) return false;
            if (review.Changes.Count == 0)
            {
                oStatusText.Text = scope == DirectoryRefreshScope.Users && !targetId.HasValue ?
                    "No changes were found for users present in Active Directory." :
                    "No Active Directory changes were found.";
                return false;
            }
            var dialog = new RefreshReviewDialog(review.Changes, scope) { Owner = this };
            if (dialog.ShowDialog() == true) return await ApplyDirectoryRefreshAsync(review, dialog.SelectedChanges);
            oStatusText.Text = "Refresh canceled. The project is unchanged.";
            return false;
        }

        internal Task<bool> ApplyDirectoryRefreshAsync(OrganizationRefresh review, DirectoryChange[] selected)
        {
            if (bBusy || !ReferenceEquals(Document, review.Source)) return Task.FromResult(false);
            return EditDocumentAsync(candidate =>
            {
                // Review the actual last placements on the working copy before committing the edit.
                var deletions = new List<OrganizationChange>();
                if (!review.Apply(candidate, selected, deletions)) return false;
                return deletions.Count == 0 || Dispatcher.Invoke(() =>
                    new ExchangeReviewDialog("Review Removed Positions",
                        $"Applying this selection will remove {deletions.Count:N0} occupied " +
                        (deletions.Count == 1 ? "position" : "positions") +
                        " from the chart, including the people listed below and their reporting links.",
                        deletions, ExchangeReviewMode.Remove) { Owner = this }.ShowDialog() == true);
            }, "Applying selected AD changes...", "Selected AD changes applied. Use Undo to reverse them.");
        }
    }
}
