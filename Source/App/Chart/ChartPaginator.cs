using System;
using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace StaffMap
{
    internal sealed class ChartPaginator : DocumentPaginator
    {
        internal const int MaximumPages = 10_000;
        internal const double Overlap = 24;
        private const double TileMargin = 24, FooterHeight = 24;

        private readonly DrawingVisual chart;
        private readonly Size chartSize;
        private readonly Thickness printerMargins;
        private readonly bool tiled;
        private readonly int firstPage;
        private readonly int lastPage;
        private Size pageSize;
        private Rect contentArea;
        internal int Columns { get; private set; }
        internal int Rows { get; private set; }

        internal ChartPaginator(DrawingVisual chart, Size chartSize, Size pageSize, Rect printableArea,
            bool tiled, int firstPage = 1, int lastPage = int.MaxValue)
        {
            if (chart == null) throw new ArgumentNullException(nameof(chart));
            if (!ValidSize(chartSize) || !ValidSize(pageSize) || printableArea.IsEmpty ||
                !new Rect(pageSize).Contains(printableArea))
                throw new ArgumentException("The chart or printable page dimensions are invalid.");
            this.chart = chart;
            this.chartSize = chartSize;
            this.tiled = tiled;
            this.firstPage = Math.Max(1, firstPage);
            this.lastPage = Math.Max(this.firstPage, lastPage);
            printerMargins = new Thickness(printableArea.Left, printableArea.Top,
                pageSize.Width - printableArea.Right, pageSize.Height - printableArea.Bottom);
            PageSize = pageSize;
        }

        private static bool ValidSize(Size size) =>
            size.Width > 0 && size.Width < double.PositiveInfinity &&
            size.Height > 0 && size.Height < double.PositiveInfinity;

        // The first page covers the full printable extent. Each extra page repeats the overlap.
        private static double TileCount(double extent, double printable) =>
            1 + Math.Ceiling(Math.Max(0, extent - printable) / (printable - Overlap));

        public override bool IsPageCountValid => true;
        public override int PageCount => Math.Max(0, Math.Min(Columns * Rows, lastPage) - firstPage + 1);
        public override IDocumentPaginatorSource Source => null;
        public override Size PageSize
        {
            get => pageSize;
            set
            {
                if (!ValidSize(value)) throw new ArgumentException("The page dimensions are invalid.");
                double margin = tiled ? TileMargin : 0;
                double footer = tiled ? FooterHeight : 0;
                double minimum = tiled ? Overlap + 1 : 0;
                double width = value.Width - printerMargins.Left - printerMargins.Right - margin * 2;
                double height = value.Height - printerMargins.Top - printerMargins.Bottom - margin * 2 - footer;
                if (width <= minimum || height <= minimum)
                    throw new ArgumentException("The printable page is too small for this chart.");

                // Reject oversized grids before narrowing the counts or changing the current layout.
                double columns = tiled ? TileCount(chartSize.Width, width) : 1;
                double rows = tiled ? TileCount(chartSize.Height, height) : 1;
                if (columns * rows > MaximumPages)
                    throw new InvalidOperationException(
                        "This chart needs more than 10,000 pages. Focus a smaller branch or use vector export.");
                pageSize = value;
                contentArea = new Rect(printerMargins.Left + margin, printerMargins.Top + margin, width, height);
                Columns = (int)columns;
                Rows = (int)rows;
            }
        }

        public override DocumentPage GetPage(int pageNumber)
        {
            if (pageNumber < 0 || pageNumber >= PageCount) return DocumentPage.Missing;

            // Number tiles across the complete chart, including pages outside the requested range.
            int index = firstPage - 1 + pageNumber;
            int column = index % Columns;
            int row = index / Columns;
            var page = new Rect(pageSize);
            var visual = new DrawingVisual();
            using (var context = visual.RenderOpen())
            {
                context.DrawRectangle(Brushes.White, null, page);
                context.PushClip(new RectangleGeometry(contentArea));
                context.PushTransform(new TranslateTransform(contentArea.X - column * (contentArea.Width - Overlap),
                    contentArea.Y - row * (contentArea.Height - Overlap)));
                context.DrawDrawing(chart.Drawing);
                context.Pop();
                context.Pop();
                if (tiled)
                {
                    var culture = CultureInfo.CurrentCulture;
                    string text = string.Format(culture, "Page {0} of {1} · Row {2}/{3} · Column {4}/{5} · " +
                        "100% · ¼ in Overlap", index + 1, Columns * Rows, row + 1, Rows, column + 1, Columns);
                    var label = new FormattedText(text, culture, FlowDirection.LeftToRight,
                        new Typeface("Segoe UI"), 10, Brushes.Black, 1)
                    {
                        MaxTextWidth = contentArea.Width, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis
                    };
                    context.DrawText(label, new Point(contentArea.Left, contentArea.Bottom + 8));
                }
            }
            return new DocumentPage(visual, pageSize, page, contentArea);
        }
    }
}
