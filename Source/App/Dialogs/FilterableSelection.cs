using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Controls;

namespace StaffMap
{
    internal sealed class FilterableSelection<T>
    {
        private readonly T[] items;
        private readonly HashSet<T> selected = new HashSet<T>();
        internal T[] SelectedItems => items.Where(selected.Contains).ToArray();

        internal FilterableSelection(IEnumerable<T> source, ListBox list, TextBox filter, TextBlock status,
            Func<T, Predicate<string>, bool> matches, params Button[] actions)
        {
            items = source.ToArray();
            list.ItemsSource = items;
            bool filtering = false;

            void UpdateStatus()
            {
                foreach (var action in actions) action.IsEnabled = selected.Count > 0;
                status.Text = $"Showing {list.Items.Count:N0} of {items.Length:N0} · {selected.Count:N0} selected";
            }

            list.SelectionChanged += (sender, args) =>
            {
                if (filtering) return;
                foreach (T item in args.RemovedItems) selected.Remove(item);
                foreach (T item in args.AddedItems) selected.Add(item);
                UpdateStatus();
            };
            filter.TextChanged += (sender, args) =>
            {
                string query = filter.Text.Trim();
                Predicate<string> contains = value =>
                    value?.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0;

                // Restore checked rows when they reappear, keeping hidden selections in the result.
                filtering = true;
                try
                {
                    list.Items.Filter = item => matches((T)item, contains);
                    foreach (T item in list.Items)
                        if (selected.Contains(item)) list.SelectedItems.Add(item);
                }
                finally { filtering = false; }
                UpdateStatus();
            };
            UpdateStatus();
        }
    }
}
