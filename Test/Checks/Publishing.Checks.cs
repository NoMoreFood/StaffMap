using StaffMap;
using System;
using System.IO;
using System.IO.Packaging;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Xps.Packaging;
using System.Xml;

internal static partial class StaffMapChecks
{
    private static void CheckPublishing(string output)
    {
        var window = new MainWindow(false);
        var canvas = (Canvas)window.FindName("oCanvas");
        var slider = (Slider)window.FindName("oSlider");
        var scroll = (ScrollViewer)window.FindName("oScrollViewer");
        var pageSize = new Size(400, 320);
        var printable = new Rect(10, 12, 380, 296);
        Require(window.CreateChartPaginator(pageSize, printable, true) == null,
            "An empty chart can be published.");
        canvas.Width = 1400;
        canvas.Height = 1000;
        var rectangle = new System.Windows.Shapes.Rectangle { Width = 1000, Height = 800, Fill = Brushes.Blue };
        Canvas.SetLeft(rectangle, 400);
        Canvas.SetTop(rectangle, 200);
        canvas.Children.Add(rectangle);
        var label = new TextBlock { Text = "Vector Chart Ω", FontSize = 18, Foreground = Brushes.White };
        Canvas.SetLeft(label, 450);
        Canvas.SetTop(label, 250);
        canvas.Children.Add(label);
        try
        {
            foreach (double zoom in new[] { .2, 1, 3 })
            {
                slider.Value = zoom;
                Layout((FrameworkElement)window.Content, 1180, 780);
                scroll.ScrollToHorizontalOffset(180);
                canvas.UpdateLayout();
                double horizontal = scroll.HorizontalOffset;
                double vertical = scroll.VerticalOffset;
                var pages = window.CreateChartPaginator(pageSize, printable, true);
                Require(pages.Columns == 4 && pages.Rows == 4 && pages.PageCount == 16,
                    "Chart pagination changes with viewport zoom or miscounts overlapping tiles.");
                var first = pages.GetPage(0);
                var last = pages.GetPage(15);
                Require(first.Size == pageSize && first.ContentBox == new Rect(34, 36, 332, 224),
                    "Pagination ignores the printer origin, margins, or footer.");
                var firstBitmap = PublishingBitmap(first);
                var lastBitmap = PublishingBitmap(last);
                Require(PublishingPixel(firstBitmap, 35, 37, Colors.Blue) &&
                    PublishingPixel(lastBitmap, 35, 37, Colors.Blue) &&
                    PublishingPixel(lastBitmap, 109, 235, Colors.Blue) &&
                    PublishingPixel(lastBitmap, 111, 237, Colors.White) &&
                    PublishingPixel(firstBitmap, 15, 20, Colors.White),
                    "Tiled printing crops chart edges or draws outside its printable area.");
                var subset = window.CreateChartPaginator(pageSize, printable, true, 16, 30);
                Require(subset.PageCount == 1 && PublishingPixel(PublishingBitmap(subset.GetPage(0)),
                    109, 235, Colors.Blue) && subset.GetPage(1) == DocumentPage.Missing &&
                    pages.GetPage(-1) == DocumentPage.Missing,
                    "A selected page range prints the wrong tiles.");
                Require(window.CreateChartPaginator(pageSize, printable, true, 17, 30).PageCount == 0,
                    "A range beyond the last page prints unexpected content.");
                string path = System.IO.Path.Combine(output, "Vector-Chart.xps");
                window.SaveChartXps(path);
                using (var package = Package.Open(path, FileMode.Open, FileAccess.Read))
                {
                    var fixedPages = package.GetParts().Where(part =>
                        part.ContentType == "application/vnd.ms-package.xps-fixedpage+xml").ToArray();
                    Require(fixedPages.Length == 1, "Vector export splits or omits the complete chart.");
                    var xml = new XmlDocument();
                    using (var stream = fixedPages[0].GetStream()) xml.Load(stream);
                    Require(xml.DocumentElement.GetAttribute("Width") == "1000" &&
                        xml.DocumentElement.GetAttribute("Height") == "800" &&
                        xml.GetElementsByTagName("Glyphs").Count > 0 &&
                        xml.GetElementsByTagName("Path").Count > 0 &&
                        !package.GetParts().Any(part => part.ContentType.StartsWith("image/")),
                        "Vector export rasterizes chart text or changes its natural size.");
                }
                using (var xps = new XpsDocument(path, FileAccess.Read))
                {
                    var saved = xps.GetFixedDocumentSequence().DocumentPaginator.GetPage(0);
                    Require(saved.Size == new Size(1000, 800) &&
                        PublishingPixel(PublishingBitmap(saved), 999, 799, Colors.Blue),
                        "The saved vector document cannot reproduce the complete chart.");
                }
                byte[] original = File.ReadAllBytes(path);
                using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    RequireThrows<IOException>(() => window.SaveChartXps(path), "Export overwrites a locked XPS.");
                Require(original.SequenceEqual(File.ReadAllBytes(path)) &&
                    !Directory.EnumerateFiles(output, ".*.tmp").Any(),
                    "A failed vector export changes the existing file or leaves temporary files.");
                Require(slider.Value == zoom && scroll.HorizontalOffset == horizontal &&
                    scroll.VerticalOffset == vertical && canvas.Children.Count == 2 &&
                    rectangle.Width == 1000 && canvas.Width == 1400,
                    "Publishing changes the chart, zoom, or scroll position.");
                if (zoom == 1)
                {
                    MainWindow.SavePng(firstBitmap, System.IO.Path.Combine(output, "Publishing-First.png"));
                    MainWindow.SavePng(lastBitmap, System.IO.Path.Combine(output, "Publishing-Last.png"));
                }
            }

            // A large vector document keeps its full size without the raster export memory cap.
            rectangle.Height = 100000;
            Layout((FrameworkElement)window.Content, 1180, 780);
            string largePath = System.IO.Path.Combine(output, "Vector-Large.xps");
            window.SaveChartXps(largePath);
            using (var xps = new XpsDocument(largePath, FileAccess.Read))
                Require(xps.GetFixedDocumentSequence().DocumentPaginator.GetPage(0).Size.Height == 100000,
                    "Large vector exports lose chart detail or clip their extent.");
            rectangle.Width = 100000;
            Layout((FrameworkElement)window.Content, 1180, 780);
            RequireThrows<InvalidOperationException>(() => window.CreateChartPaginator(pageSize, printable, true),
                "An unreasonable print job is submitted without a bounded page count.");
        }
        finally { window.Close(); }
    }

    private static BitmapSource PublishingBitmap(DocumentPage page)
    {
        if (page.Visual is FrameworkElement element)
        {
            element.Measure(page.Size);
            element.Arrange(new Rect(page.Size));
            element.UpdateLayout();
        }
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(page.Size.Width), (int)Math.Ceiling(page.Size.Height),
            96, 96, PixelFormats.Pbgra32);
        bitmap.Render(page.Visual);
        return bitmap;
    }

    private static bool PublishingPixel(BitmapSource bitmap, int x, int y, Color color)
    {
        var pixel = new byte[4];
        bitmap.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
        return pixel[0] == color.B && pixel[1] == color.G && pixel[2] == color.R && pixel[3] == color.A;
    }
}
