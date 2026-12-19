using System;
using System.Windows;
using System.Windows.Input;

namespace StaffMap
{
    internal partial class MessageDialog : Window
    {
        private MessageBoxResult result;

        private MessageDialog(string message, MessageBoxButton buttons, MessageBoxResult defaultResult)
        {
            InitializeComponent();
            oMessage.Text = message;
            MaxWidth = Math.Min(520, SystemParameters.WorkArea.Width);
            MaxHeight = Math.Min(480, SystemParameters.WorkArea.Height);
            SourceInitialized += (sender, args) => AppTheme.ApplyTitleBar(this);

            // Keep the message box copy shortcut available while a button has focus.
            CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy,
                (sender, args) => UserStruct.CopyText(message)));

            // Closing the window or pressing Escape must never confirm a change.
            bool question = buttons == MessageBoxButton.YesNo || buttons == MessageBoxButton.YesNoCancel;
            bool cancel = buttons == MessageBoxButton.YesNoCancel || buttons == MessageBoxButton.OKCancel;
            result = cancel ? MessageBoxResult.Cancel : question ? MessageBoxResult.No : MessageBoxResult.OK;
            if (question)
            {
                oIcon.Text = "\uE897";
                oAccept.Content = "_Yes";
                oNo.Visibility = Visibility.Visible;
            }
            if (cancel) oCancel.Visibility = Visibility.Visible;
            (cancel ? oCancel : question ? oNo : oAccept).IsCancel = true;
            oAccept.Click += (sender, args) => Answer(question ? MessageBoxResult.Yes : MessageBoxResult.OK);
            oNo.Click += (sender, args) => Answer(MessageBoxResult.No);

            // Enter activates the focused button even when another button is marked as the default.
            var initial = defaultResult == MessageBoxResult.No ? oNo :
                defaultResult == MessageBoxResult.Cancel ? oCancel : oAccept;
            initial.IsDefault = true;
            Loaded += (sender, args) => initial.Focus();
        }

        private void Answer(MessageBoxResult choice)
        {
            result = choice;
            Close();
        }

        internal static MessageBoxResult Show(Window owner, string message, string title = "Staff Map",
            MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxResult defaultResult = MessageBoxResult.None)
        {
            var dialog = new MessageDialog(message, buttons, defaultResult) { Owner = owner, Title = title };
            dialog.ShowDialog();
            return dialog.result;
        }
    }
}
