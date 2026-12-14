using System;
using System.Diagnostics;
using System.IO;
using System.IO.Packaging;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Xps.Packaging;

namespace StaffMap
{
    public partial class MainWindow
    {
        private void ShowPublishingProgress(string message)
        {
            // Paint the busy state before synchronous printing or export occupies the UI thread.
            SetBusy(true, message);
            Dispatcher.Invoke(DispatcherPriority.Render, new Action(() => { }));
        }

        internal ChartPaginator CreateChartPaginator(Size? pageSize = null, Rect? printableArea = null,
            bool tiled = false, int firstPage = 1, int lastPage = int.MaxValue)
        {
            Rect bounds = GetChartBounds();
            if (bounds.IsEmpty) return null;
            Size page = pageSize ?? bounds.Size;
            return new ChartPaginator(CreatePrintVisual(bounds.Size, bounds), bounds.Size, page,
                printableArea ?? new Rect(page), tiled, firstPage, lastPage);
        }

        internal void SaveChartXps(string path)
        {
            var paginator = CreateChartPaginator();
            if (paginator == null) throw new InvalidOperationException("There is no chart to export.");
            OrganizationFile.WriteExport(path, temporary =>
            {
                using (var package = Package.Open(temporary, FileMode.CreateNew, FileAccess.ReadWrite))
                using (var document = new XpsDocument(package, CompressionOption.Maximum, temporary))
                    XpsDocument.CreateXpsDocumentWriter(document).Write(paginator);
            });
        }

        private void ExportVector_Click(object sender, RoutedEventArgs e)
        {
            if (bBusy || oActiveOrgLevel == null) return;
            string path = PromptSaveFile("Save Vector Chart", "XPS Document (*.xps)|*.xps", ".xps");
            if (path == null) return;
            try
            {
                ShowPublishingProgress("Saving vector chart...");
                SaveChartXps(path);
                oStatusText.Text = "Vector chart saved. Open it with an XPS viewer to zoom without losing detail.";
            }
            catch (Exception exception)
            {
                Trace.WriteLine(exception);
                oStatusText.Text = "The vector chart could not be saved. " + exception.Message;
            }
            finally { if (!bClosing) SetBusy(false); }
        }

        private void PrintPages_Click(object sender, RoutedEventArgs e)
        {
            if (bBusy || oActiveOrgLevel == null) return;
            try
            {
                var dialog = new PrintDialog
                {
                    UserPageRangeEnabled = true, MinPage = 1, MaxPage = ChartPaginator.MaximumPages
                };
                if (dialog.ShowDialog() != true) return;

                // Constrain the driver's imageable area to the oriented paper size.
                var capabilities = dialog.PrintQueue.GetPrintCapabilities(dialog.PrintTicket);
                var imageable = capabilities.PageImageableArea;
                var pageSize = new Size(capabilities.OrientedPageMediaWidth ?? dialog.PrintableAreaWidth,
                    capabilities.OrientedPageMediaHeight ?? dialog.PrintableAreaHeight);
                var printable = new Rect(pageSize);
                if (imageable != null)
                    printable.Intersect(new Rect(imageable.OriginWidth, imageable.OriginHeight,
                        imageable.ExtentWidth, imageable.ExtentHeight));

                var paginator = dialog.PageRangeSelection == PageRangeSelection.UserPages ?
                    CreateChartPaginator(pageSize, printable, true,
                        dialog.PageRange.PageFrom, dialog.PageRange.PageTo) :
                    CreateChartPaginator(pageSize, printable, tiled: true);
                if (paginator == null) return;
                if (paginator.PageCount == 0)
                {
                    oStatusText.Text = "The selected page range does not contain any chart pages.";
                    return;
                }
                ShowPublishingProgress($"Printing {paginator.PageCount:N0} pages at 100%...");
                dialog.PrintDocument(paginator, "Staff Map");
                oStatusText.Text =
                    $"Sent {paginator.PageCount:N0} pages to the printer. Adjacent pages overlap by ¼ inch.";
            }
            catch (Exception exception)
            {
                Trace.WriteLine(exception);
                oStatusText.Text = "The chart could not be printed. " + exception.Message;
            }
            finally { if (!bClosing) SetBusy(false); }
        }
    }
}
