using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Level = StaffMap.OrgLevelConstruction.OrgLevel;

namespace StaffMap
{
    public partial class MainWindow
    {
        private bool updatingAuthoring;

        // SelectedValue can still contain the previous value while WPF is changing the selection.
        private Guid? SelectedDepartmentId => oBuildDepartment.SelectedItem is KeyValuePair<Guid, string> choice ?
            choice.Key : (Guid?)null;
        private Guid? SelectedPersonId => oBuildPosition.SelectedItem is ChartEntryDialog.PositionChoice selection ?
            Document?.Positions.Find(position => position.Id == selection.Id)?.PersonId : null;

        private void UpdateAuthoringCommands()
        {
            oBuildTab.Visibility = Document == null ? Visibility.Collapsed : Visibility.Visible;
            if (Document == null) return;
            updatingAuthoring = true;
            try
            {
                var root = focusPath[0];
                var visible = new HashSet<Guid>(OrgLevelConstruction.Levels(root).Select(level => level.DocumentId));
                oBuildDepartment.ItemsSource = ChartEntryDialog.DepartmentChoices(Document, root.DocumentId)
                    .Where(choice => visible.Contains(choice.Key)).ToArray();
                oBuildDepartment.SelectedValue = oActiveOrgLevel.DocumentId;
            }
            finally { updatingAuthoring = false; }
            UpdatePositionChoices();
        }

        private void UpdatePositionChoices()
        {
            if (Document == null || !(SelectedDepartmentId is Guid id)) return;
            var department = Document.Departments.Single(item => item.Id == id);
            Guid? selected = oBuildPosition.SelectedValue as Guid?;
            var positions = new HashSet<Guid>(department.PositionIds);
            oBuildPosition.ItemsSource = positions.Count == 0 ? Array.Empty<ChartEntryDialog.PositionChoice>() :
                ChartEntryDialog.PositionChoices(Document,
                    Document.Positions.Where(item => positions.Contains(item.Id)));
            oBuildPosition.SelectedValue = selected;
            if (oBuildPosition.SelectedIndex < 0) oBuildPosition.SelectedIndex = 0;
            oBuildPosition.IsEnabled = positions.Count > 0;
            oRemoveDepartment.Visibility = id == Document.RootDepartmentId ? Visibility.Collapsed : Visibility.Visible;
            UpdatePositionCommands();
        }

        private void UpdatePositionCommands()
        {
            oEditPositionsGroup.Visibility = oEditPosition.Visibility = oRemovePosition.Visibility =
                oBuildPosition.SelectedItem != null ? Visibility.Visible : Visibility.Collapsed;
            bool group = SelectedDepartmentId is Guid departmentId &&
                OrganizationRefresh.CanRefresh(Document, DirectoryRefreshScope.Groups, departmentId);
            bool user = SelectedPersonId is Guid id &&
                OrganizationRefresh.CanRefresh(Document, DirectoryRefreshScope.Users, id);
            oRefreshGroup.Visibility = group ? Visibility.Visible : Visibility.Collapsed;
            oRefreshUser.Visibility = user ? Visibility.Visible : Visibility.Collapsed;
            oRefreshSelectionGroup.Visibility = group || user ? Visibility.Visible : Visibility.Collapsed;
        }

        private void BuildDepartment_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (updatingAuthoring || Document == null) return;
            UpdatePositionChoices();
            if (SelectedDepartmentId is Guid id) ShowAuthoringDepartment(id);
        }

        private void BuildPosition_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (oEditPosition != null) UpdatePositionCommands();
        }

        private void ShowAuthoringDepartment(Guid id)
        {
            if (oActiveOrgLevel == null || oActiveOrgLevel.DocumentId == id) return;

            // A shared container can have several parents. Use the first shortest path from the chart root.
            var current = focusPath[0];
            var parents = new Dictionary<Level, Level> { [current] = null };
            var pending = new Queue<Level>();
            while (current.DocumentId != id)
            {
                foreach (var child in current.oSubs)
                {
                    if (parents.ContainsKey(child)) continue;
                    parents.Add(child, current);
                    pending.Enqueue(child);
                }
                if (pending.Count == 0) return;
                current = pending.Dequeue();
            }
            var previous = CaptureView();
            focusPath.Clear();
            for (; current != null; current = parents[current]) focusPath.Add(current);
            focusPath.Reverse();
            ShowFocusedDepartment(previous: previous);
        }

        private async void Authoring_Click(object sender, RoutedEventArgs e)
        {
            if (bBusy || Document == null || !(oBuildDepartment.SelectedValue is Guid departmentId)) return;
            Guid? positionId = oBuildPosition.SelectedValue as Guid?;
            if ((sender == oEditPosition || sender == oRemovePosition) && !positionId.HasValue) return;
            if (sender == oRefreshGroup) await RefreshDirectoryAsync(DirectoryRefreshScope.Groups, departmentId);
            else if (sender == oRefreshUser)
            {
                if (SelectedPersonId is Guid id) await RefreshDirectoryAsync(DirectoryRefreshScope.Users, id);
            }
            else if (sender == oRemoveDepartment) await RemoveEntryAsync(departmentId, null);
            else if (sender == oRemovePosition) await RemoveEntryAsync(departmentId, positionId);
            else if (sender == oAddDepartment || sender == oEditDepartment)
                await ShowEntryAsync(new ChartEntryDialog(Document, departmentId,
                    sender == oAddDepartment ? null : Document.Departments.Single(item => item.Id == departmentId)));
            else
                await ShowPositionAsync(departmentId, sender == oEditPosition ? positionId : null,
                    vacant: sender == oAddVacancy);
        }

        private Task ShowPositionAsync(Guid departmentId, Guid? positionId, bool vacant = false)
        {
            var position = positionId.HasValue ? Document.Positions.Single(item => item.Id == positionId) : null;
            return ShowEntryAsync(new ChartEntryDialog(Document, departmentId, position,
                position == null ? vacant : !position.PersonId.HasValue));
        }

        private async Task ShowEntryAsync(ChartEntryDialog dialog)
        {
            dialog.Owner = this;
            if (dialog.ShowDialog() == true) await SaveEntryAsync(dialog);
        }

        internal async Task<bool> SaveEntryAsync(ChartEntryDialog dialog)
        {
            if (dialog.Change == null) return false;
            bool newDepartment = dialog.IsDepartment && !Document.Departments.Any(item => item.Id == dialog.EntryId);
            bool saved = await EditDocumentAsync(dialog.Change, "Updating organization...", "Organization updated.");
            if (!saved || newDepartment) return saved;
            ShowAuthoringDepartment(dialog.DepartmentId);
            if (!dialog.IsDepartment) oBuildPosition.SelectedValue = dialog.EntryId;
            return true;
        }

        private async Task RemoveEntryAsync(Guid departmentId, Guid? positionId)
        {
            if (bBusy || Document == null) return;
            string message;
            if (positionId.HasValue)
                message = "Remove this position from all containers and remove its person's details? " +
                    "Its direct reports will have no manager. You can undo this change.";
            else
            {
                if (departmentId == Document.RootDepartmentId) return;
                message = "Remove this container and its subtree from all placements? " +
                    "Shared containers and positions still used elsewhere will be kept. " +
                    "Reporting lines to removed positions will be cleared. You can undo this change.";
            }
            if (MessageBox.Show(this, message, positionId.HasValue ? "Remove Position" : "Remove Container",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            await EditDocumentAsync(candidate => positionId.HasValue ? candidate.RemovePosition(positionId.Value) :
                candidate.RemoveDepartment(departmentId), "Removing...", "Removed. Use Undo to restore it.");
        }

        internal void AddAuthoringMenuItems(ContextMenu menu, FrameworkElement source)
        {
            if (bBusy || Document == null) return;
            var card = Ancestor<OrgLevelControl>(source);
            var person = source as OrgIndividual;
            var scope = person == null ? DirectoryRefreshScope.Groups : DirectoryRefreshScope.Users;
            Guid? target = person == null ? card?.Organization?.DocumentId :
                Document.Positions.Find(position => position.Id == person.UserStructSource.PositionId)?.PersonId;
            if (target.HasValue && OrganizationRefresh.CanRefresh(Document, scope, target))
                AddAuthoringAction(menu, person == null ? "Refresh Group..." : "Refresh User...",
                    () => RefreshDirectoryAsync(scope, target));
            if (card?.Organization == null ||
                !Document.Departments.Any(item => item.Id == card.Organization.DocumentId))
                return;
            Guid departmentId = card.Organization.DocumentId;
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            if (person != null)
            {
                Guid id = person.UserStructSource.PositionId;
                AddAuthoringAction(menu, "Edit Position...", () => ShowPositionAsync(departmentId, id));
                AddAuthoringAction(menu, "Remove Position...", () => RemoveEntryAsync(departmentId, id));
                return;
            }
            AddAuthoringAction(menu, "Add Container...", () => ShowEntryAsync(new ChartEntryDialog(Document,
                departmentId, (OrganizationDepartment)null)));
            AddAuthoringAction(menu, "Add Person...", () => ShowPositionAsync(departmentId, null));
            AddAuthoringAction(menu, "Add Vacancy...", () => ShowPositionAsync(departmentId, null, vacant: true));
            AddAuthoringAction(menu, "Edit Container...", () => ShowEntryAsync(new ChartEntryDialog(Document,
                departmentId, Document.Departments.Single(item => item.Id == departmentId),
                card.ParentDepartment?.Organization.DocumentId)));
            if (departmentId != Document.RootDepartmentId)
                AddAuthoringAction(menu, "Remove Container...", () => RemoveEntryAsync(departmentId, null));
        }

        private void AddAuthoringAction(ContextMenu menu, string label, Func<Task> action)
        {
            var item = new MenuItem { Header = label };
            item.Click += async (sender, args) => { if (!bBusy) await action(); };
            menu.Items.Add(item);
        }
    }
}
