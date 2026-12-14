using StaffMap;
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Ribbon;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

internal static partial class StaffMapChecks
{
    private static void CheckRecalculationAnimation(string output)
    {
        var window = new MainWindow(false)
        {
            WindowState = WindowState.Normal, Left = -2000, Top = -2000, ShowInTaskbar = false,
            ConfirmSaveChanges = () => MessageBoxResult.No
        };
        var progress = (ProgressBar)window.FindName("oProgress");
        var ribbon = (Ribbon)window.FindName("oRibbon");
        var status = (TextBlock)window.FindName("oStatusText");
        var canvas = (Canvas)window.FindName("oCanvas");
        var flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var setBusy = typeof(MainWindow).GetMethod("SetBusy", flags);
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(window.Dispatcher));
        int starts = 0;
        var busyProperty = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(
            ProgressBar.IsIndeterminateProperty, typeof(ProgressBar));
        EventHandler busyChanged = (sender, args) => { if (progress.IsIndeterminate) starts++; };
        busyProperty.AddValueChanged(progress, busyChanged);
        Dispatcher animationDispatcher = null;
        try
        {
            window.Show();
            Complete(ImportFixture(window, MergerFixture()));
            Require(((RibbonToggleButton)window.FindName("oLayoutTreeVertical")).IsChecked == true &&
                canvas.Children.OfType<OrgLevelControl>().Any(), "A new chart does not open in Tree view.");

            // Every route through the shared layout method must start and clear the busy state.
            Action[] changes =
            {
                () => ((RibbonToggleButton)window.FindName("oLayoutHorizontalCondensed")).IsChecked = true,
                () => ((RibbonToggleButton)window.FindName("oLayoutTreeVertical")).IsChecked = true,
                () => ((RibbonToggleButton)window.FindName("oLayoutVerticalCondensed")).IsChecked = true,
                () => ((RibbonCheckBox)window.FindName("oShowTelephone")).IsChecked = true,
                () => ((RibbonCheckBox)window.FindName("oShowLegend")).IsChecked = false,
                () => ((ComboBox)window.FindName("oFontSelection")).SelectedValue = "Arial",
                () => ((ComboBox)window.FindName("oVisibleLevels")).SelectedIndex = 2,
                () => Click(window, "oExpandAll"),
                () => ((ComboBox)window.FindName("oFilterOccupancy")).SelectedIndex = 1,
                () => typeof(MainWindow).GetMethod("ClearFilters_Click", flags)
                    .Invoke(window, new object[] { null, new RoutedEventArgs() }),
                () =>
                {
                    var chart = canvas.Children[0];
                    ((RibbonCheckBox)window.FindName("oShowDottedLines")).IsChecked = false;
                    Require(canvas.Children[0] == chart, "Toggling dotted lines rebuilds a chart with no such links.");
                },
                () => Click(Descendants<OrgLevelControl>(canvas).First(), "oBranchButton"),
                () => Complete(AuthoringChange(window, document =>
                {
                    document.Name = "Renamed Organization";
                    return true;
                })),
                () => Complete(window.UndoEditAsync())
            };
            for (int index = 0; index < changes.Length; index++)
            {
                int before = starts;
                changes[index]();
                Require(starts > before && !progress.IsIndeterminate && ribbon.IsEnabled &&
                    status.Text != "Recalculating graph...", $"Graph change {index} skipped or left its animation: " +
                    $"starts {starts - before}, running {progress.IsIndeterminate}.");
            }

            // A nested rebuild must keep the importing/editing operation busy until its caller finishes.
            setBusy.Invoke(window, new object[] { true, "Importing organizations..." });
            ((RibbonToggleButton)window.FindName("oLayoutTreeVertical")).IsChecked = true;
            Require(progress.IsIndeterminate && !ribbon.IsEnabled && status.Text == "Importing organizations...",
                "Recalculating the graph clears its caller's busy state or status.");
            DrainPresenceEvents();
            var animation = (BusyAnimation)progress;
            animationDispatcher = (Dispatcher)typeof(BusyAnimation).GetField("animationDispatcher", flags)
                .GetValue(animation);
            var movement = (TranslateTransform)typeof(BusyAnimation).GetField("offset", flags).GetValue(animation);
            var drawing = (DrawingVisual)typeof(BusyAnimation).GetField("drawing", flags).GetValue(animation);
            double first = 0;
            byte[] firstPixels = null;
            int width = (int)Math.Ceiling(progress.ActualWidth);
            Action<string> capture = name => animationDispatcher.Invoke(DispatcherPriority.ApplicationIdle,
            new Action(() =>
            {
                var bitmap = new RenderTargetBitmap(width, 4, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(drawing);
                var pixels = new byte[width * 4 * 4];
                bitmap.CopyPixels(pixels, width * 4, 0);
                if (firstPixels == null)
                {
                    firstPixels = pixels;
                    first = movement.X;
                }
                else Require(Math.Abs(movement.X - first) > 1 && !firstPixels.SequenceEqual(pixels),
                    "The running animation freezes while the window thread recalculates the graph.");
                MainWindow.SavePng(bitmap, Path.Combine(output, name));
            }));
            capture("Busy-First.png");
            Thread.Sleep(250);
            capture("Busy-Running.png");
            setBusy.Invoke(window, new object[] { false, null });
            DrainPresenceEvents();
            animationDispatcher.Invoke(new Action(() => Require(!movement.HasAnimatedProperties,
                "The hidden busy indicator keeps animating while idle.")));

            // Cleanup must also run when constructing the chart throws.
            var root = (OrgLevelConstruction.OrgLevel)WindowField("oActiveOrgLevel").GetValue(window);
            var savedReports = root.oReports.ToArray();
            root.oReports.Add(null);
            bool failed = false;
            try
            {
                typeof(MainWindow).GetMethod("GenerateLayout", flags).Invoke(window,
                    new object[] { true, false, new Size() });
            }
            catch (TargetInvocationException) { failed = true; }
            finally
            {
                root.oReports.Clear();
                root.oReports.AddRange(savedReports);
            }
            Require(failed && !progress.IsIndeterminate && ribbon.IsEnabled,
                "A failed graph calculation leaves its busy state active.");
        }
        finally
        {
            busyProperty.RemoveValueChanged(progress, busyChanged);
            window.Close();
            DrainPresenceEvents();
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
        Require(animationDispatcher != null &&
            SpinWait.SpinUntil(() => animationDispatcher.HasShutdownFinished, 2000),
            "Closing the window leaves an animation dispatcher running.");
        Console.WriteLine("Graph animation: recalculation routes, independent frames, failure, and cleanup passed.");
    }
}
