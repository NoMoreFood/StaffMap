using System.Windows.Controls;
using System.Windows.Input;
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;

namespace StaffMap
{
    public partial class OrgIndividual : UserControl
    {
        public UserStruct UserStructSource { get; }
        internal TextBlock TitleField { get; }
        internal TextBlock EmployeeNumberField { get; }
        private readonly Action<IEnumerable<UserStruct>> startConversation;

        public OrgIndividual(UserStruct user) : this(user, OfficePresence.StartConversation)
        {
        }

        internal OrgIndividual(UserStruct user, Action<IEnumerable<UserStruct>> startConversation)
        {
            this.startConversation = startConversation;
            UserStructSource = user;
            InitializeComponent();
            DataContext = user;

            if (user.IsVacant) FontStyle = user.PositionFontStyle;

            // Build optional detail labels only when they are selected and have a value.
            var fields = ((StackPanel)Content).Children;
            if (UserStruct.TitleVisible == Visibility.Visible && !user.IsVacant &&
                !string.IsNullOrWhiteSpace(user.TitleText))
            {
                TitleField = CreateDetailLabel(user.TitleText);
                fields.Insert(fields.IndexOf(oDisplayName) + 1, TitleField);
            }
            if (UserStruct.EmployeeNumberVisible == Visibility.Visible && !user.IsVacant &&
                !string.IsNullOrWhiteSpace(user.EmployeeNumber))
            {
                EmployeeNumberField = CreateDetailLabel("Employee Number: " + user.EmployeeNumber);
                fields.Insert(fields.IndexOf(oTelephone), EmployeeNumberField);
            }
            if (user.CustomValues != null)
            {
                // Labels and badges use the same refined values as the ribbon filters.
                foreach (var field in user.RibbonFields)
                {
                    if (field.Display == "none" || !field.IsChecked(user.FieldVisibility) ||
                        !user.CustomValues.TryGetValue(field.Key, out var values)) continue;
                    if (field.Display == "label")
                    {
                        fields.Add(CreateDetailLabel(field.Label + ": " + string.Join(", ", values)));
                        continue;
                    }
                    foreach (string value in values)
                    {
                        string description = field.Label + ": " + value;
                        var text = new TextBlock { Text = DisplayNameRules.SingleLine(value) };
                        text.SetResourceReference(TextBlock.ForegroundProperty, "ChartSelectedTextBrush");
                        var badge = new Border { Child = text, CornerRadius = new CornerRadius(4),
                            Padding = new Thickness(5, 1, 5, 1), Margin = new Thickness(6, 0, 0, 0),
                            HorizontalAlignment = HorizontalAlignment.Left,
                            VerticalAlignment = VerticalAlignment.Center, ToolTip = description };
                        badge.SetResourceReference(Border.BackgroundProperty, "ChartSelectedBrush");
                        AutomationProperties.SetName(badge, description);
                        fields.Add(badge);
                    }
                }
            }
            Focusable = true;
            IsTabStop = true;
            ContextMenu = new ContextMenu();
            ContextMenu.Opened += ContactMenu_Opened;
        }

        private void ContactMenu_Opened(object sender, RoutedEventArgs e)
        {
            // Defer menu items and their handlers until the first time this row's menu opens.
            if (ContextMenu.Items.Count > 0) return;
            var user = UserStructSource;
            if (user.CanChat)
            {
                AddAction("View Contact Card",
                    () => (Window.GetWindow(this) as MainWindow)?.ShowContactCard(this, user));
                AddAction("Chat", StartChat);
            }
            if (user.CanEmail)
            {
                AddAction("Email", () => UserStruct.SendEmail(new[] { user }));
                AddAction("Copy Email", () => UserStruct.CopyText(user.Email));
            }
            if (!string.IsNullOrWhiteSpace(user.Telephone))
                AddAction("Copy Phone", () => UserStruct.CopyText(user.Telephone));
            AddAction("View Details", () => MessageBox.Show("Name: " + user.NameText + "\n" + user.ContactDetails,
                "Person Details", MessageBoxButton.OK, MessageBoxImage.Information));
            (Window.GetWindow(this) as MainWindow)?.AddAuthoringMenuItems(ContextMenu, this);
        }

        private static TextBlock CreateDetailLabel(string text)
        {
            var label = new TextBlock { Text = DisplayNameRules.SingleLine(text), Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center };
            label.SetResourceReference(TextBlock.ForegroundProperty, "ChartSecondaryTextBrush");
            return label;
        }

        private void AddAction(string header, Action action)
        {
            var item = new MenuItem { Header = header };
            item.Click += (sender, args) => action();
            ContextMenu.Items.Add(item);
        }

        internal void UseCardLayout(bool compact = false)
        {
            var fields = (StackPanel)Content;
            fields.Orientation = Orientation.Vertical;
            fields.Children.Remove(oPresence);
            fields.Children.Remove(oDisplayName);
            var heading = new DockPanel();
            DockPanel.SetDock(oPresence, Dock.Left);
            heading.Children.Add(oPresence);
            heading.Children.Add(oDisplayName);
            double indent = 0;
            if (compact)
            {
                // Align details with the name when the compact presence indicator is shown.
                const double dotSize = 7, gap = 4;
                Margin = new Thickness(0);
                oPresence.Width = oPresence.Height = oPresenceDot.Width = oPresenceDot.Height = dotSize;
                oPresence.Margin = new Thickness(0, 0, gap, 0);
                if (UserStruct.ContactVisible == Visibility.Visible) indent = dotSize + gap;
            }
            else oDisplayName.FontWeight = FontWeights.SemiBold;
            fields.Children.Insert(0, heading);

            // Tighten stacked text by half the font's extra line spacing. Keep badges separate.
            double leading = Math.Max(0, FontFamily.LineSpacing - 1) * (FontSize - 1);
            var margin = new Thickness(indent, compact ? -leading / 2 : 3, 0, 0);
            foreach (FrameworkElement element in fields.Children)
            {
                if (element == heading) continue;
                element.Margin = compact && element is Border ? new Thickness(indent, 1, 0, 0) : margin;
                if (!compact || !(element is TextBlock field)) continue;
                field.FontSize = FontSize - 1;
                field.FontWeight = FontWeights.Normal;
            }
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            e.Handled = Focus();
        }

        private void StartChat() => startConversation(new[] { UserStructSource });

        private void UserControl_PreviewMouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left || !UserStructSource.CanChat) return;
            e.Handled = true;
            StartChat();
        }

        private void UserControl_KeyDown(object sender, KeyEventArgs e)
        {
            if (!UserStructSource.CanChat || (e.Key != Key.Enter && e.Key != Key.Space)) return;
            e.Handled = true;
            StartChat();
        }
    }
}
