using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace StaffMap
{
    internal enum ExchangeReviewMode { Compare, Import, Remove }

    internal partial class ExchangeReviewDialog : Window
    {
        private readonly OrganizationChange[] changes;

        internal ExchangeReviewDialog(string title, string description, IEnumerable<OrganizationChange> changes,
            ExchangeReviewMode mode = ExchangeReviewMode.Compare)
        {
            this.changes = changes.ToArray();
            InitializeComponent();
            Title = title;
            oDescription.Text = description;
            Width = Math.Min(Width, SystemParameters.WorkArea.Width);
            Height = Math.Min(Height, SystemParameters.WorkArea.Height);
            oChanges.ItemsSource = this.changes;
            if (mode == ExchangeReviewMode.Import)
            {
                oBeforeColumn.Header = "Containers";
                oAfterColumn.Header = "Details";
                oChanges.Columns[0].Header = "Record";
            }
            else if (mode == ExchangeReviewMode.Remove)
            {
                oChanges.Columns[0].Visibility = Visibility.Collapsed;
                oChanges.Columns[1].Header = "Person";
                oBeforeColumn.Header = "Position";
                oAfterColumn.Header = "Directory Identity";
                oAccept.Content = "_Apply Changes";
                oAccept.IsDefault = false;
                oCancel.IsDefault = true;
            }
            else
            {
                oAccept.Visibility = Visibility.Collapsed;
                oCancel.Content = "_Close";
                oCancel.IsDefault = true;
            }
            Filter_TextChanged(null, null);
            Loaded += (sender, args) => oFilter.Focus();
        }

        private void Changes_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            // Let the last column fill unused space while all columns grow to fit newly visible rows.
            if (e.ViewportWidthChange == 0 && e.ExtentWidthChange == 0) return;
            double used = oChanges.Columns.Where(column => column != oAfterColumn &&
                column.Visibility == Visibility.Visible).Sum(column => column.ActualWidth);
            oAfterColumn.MinWidth = Math.Max(120, Math.Floor(e.ViewportWidth - used));
        }

        private void Filter_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (oChanges == null) return;
            string query = oFilter.Text.Trim();
            bool Contains(string value) => value?.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0;
            bool Matches(object item)
            {
                var change = (OrganizationChange)item;
                return Contains(change.Change) || Contains(change.Item) ||
                    Contains(change.Before) || Contains(change.After);
            }
            oChanges.Items.Filter = query.Length == 0 ? null : new Predicate<object>(Matches);
            oCount.Text = $"{oChanges.Items.Count:N0} of {changes.Length:N0} records";
        }

        private void Accept_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = true;
        }
    }
}
