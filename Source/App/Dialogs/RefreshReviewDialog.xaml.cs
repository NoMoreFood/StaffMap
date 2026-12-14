using System;
using System.Collections.Generic;
using System.Windows;

namespace StaffMap
{
    internal partial class RefreshReviewDialog : Window
    {
        private readonly FilterableSelection<DirectoryChange> selection;
        internal DirectoryChange[] SelectedChanges => selection.SelectedItems;

        internal RefreshReviewDialog(IEnumerable<DirectoryChange> changes,
            DirectoryRefreshScope scope = DirectoryRefreshScope.All)
        {
            InitializeComponent();
            if (scope == DirectoryRefreshScope.Groups)
            {
                Title = "Review AD Group Changes";
                oInstructions.Text = "Choose group details and membership changes to apply. " +
                    "New nested groups include their directory members.";
            }
            else if (scope == DirectoryRefreshScope.Users)
            {
                Title = "Review AD User Changes";
                oInstructions.Text = "Choose user details and reporting changes to apply.";
            }
            Width = Math.Min(Width, SystemParameters.WorkArea.Width);
            Height = Math.Min(Height, SystemParameters.WorkArea.Height);
            selection = new FilterableSelection<DirectoryChange>(changes, oChanges, oFilter, oSelectionStatus,
                (change, contains) => contains(change.Item) || contains(change.Field) ||
                contains(change.Current) || contains(change.Incoming), oApply);
            Loaded += (sender, args) => oFilter.Focus();
        }

        private void SelectShown_Click(object sender, RoutedEventArgs e) => oChanges.SelectAll();

        private void Apply_Click(object sender, RoutedEventArgs e)
        {
            if (oApply.IsEnabled) DialogResult = true;
        }
    }
}
