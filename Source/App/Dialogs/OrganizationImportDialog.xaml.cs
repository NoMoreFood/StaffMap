using System;
using System.Collections.Generic;
using System.Windows;

namespace StaffMap
{
    internal partial class OrganizationImportDialog : Window
    {
        private readonly FilterableSelection<OrgLevelConstruction.OrganizationGroup> selection;
        internal OrgLevelConstruction.OrganizationGroup[] SelectedGroups => selection.SelectedItems;
        internal bool ReplaceMap { get; private set; }

        internal OrganizationImportDialog(IEnumerable<OrgLevelConstruction.OrganizationGroup> groups,
            bool hasMap = false, bool selectAll = false)
        {
            InitializeComponent();
            Width = Math.Min(Width, SystemParameters.WorkArea.Width);
            Height = Math.Min(Height, SystemParameters.WorkArea.Height);
            if (hasMap)
            {
                oInstructions.Text = "Add the selected groups to the current map or replace its contents?";
                oImport.Content = "_Add to Map";
                oReplace.Visibility = Visibility.Visible;
            }
            selection = new FilterableSelection<OrgLevelConstruction.OrganizationGroup>(groups, oGroups, oFilter,
                oSelectionStatus, (group, contains) => contains(group.Name) || contains(group.Description) ||
                contains(group.NameText) || contains(group.DescriptionText), oImport, oReplace);
            if (selectAll) oGroups.SelectAll();
            Loaded += (sender, args) => oFilter.Focus();
        }

        private void Import_Click(object sender, RoutedEventArgs e)
        {
            if (!oImport.IsEnabled) return;
            ReplaceMap = sender == oReplace;
            DialogResult = true;
        }
    }
}
