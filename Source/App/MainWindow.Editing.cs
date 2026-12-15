using System;
using System.Collections.Generic;
using System.Configuration;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace StaffMap
{
    public partial class MainWindow
    {
        internal sealed class ChartMove
        {
            internal OrganizationDocument Document;
            internal Guid DepartmentId;
            internal Guid SourceParentId;
            internal Guid? PositionId;
            private Func<Guid, Guid?, string> checkTarget;

            internal string TargetError(Guid department, Guid? manager)
            {
                // Memberships and reporting links stay fixed while the pointer crosses potential destinations.
                if (checkTarget == null)
                    checkTarget = PositionId.HasValue ? Document.PositionMoveValidator(PositionId.Value, DepartmentId) :
                        Document.DepartmentMoveValidator(DepartmentId, SourceParentId);
                return checkTarget(department, manager);
            }
        }

        private sealed class DropOutline : Adorner
        {
            internal DropOutline(UIElement target) : base(target) { IsHitTestVisible = false; }
            protected override void OnRender(DrawingContext context)
            {
                context.DrawRoundedRectangle(null, new Pen((Brush)FindResource("ChartAccentBrush"), 3),
                    new Rect(AdornedElement.RenderSize), 4, 4);
            }
        }

        private readonly List<(byte[] Data, long Revision)> undoEdits = new List<(byte[], long)>();
        private readonly List<(byte[] Data, long Revision)> redoEdits = new List<(byte[], long)>();
        private long editRevision;
        private long nextEditRevision;
        private long savedEditRevision = -1;
        private ChartMove pendingMove;
        private ChartMove activeMove;
        private Point dragStart;
        private bool dropAccepted;
        private DropOutline dropOutline;
        private FrameworkElement dropTarget;
        private Guid dropDepartment;
        private Guid? dropManager;
        private string dropError;
        private DateTime nextDragScroll;

        private void InitializeEditing()
        {
            void EnableDrop(UIElement target)
            {
                target.AllowDrop = true;
                target.DragOver += Chart_DragOver;
                target.DragLeave += Chart_DragLeave;
                target.Drop += Chart_Drop;
            }

            EnableDrop(oScrollViewer);
            EnableDrop(oBreadcrumbs);
        }

        private void ResetEditHistory(bool dirty)
        {
            undoEdits.Clear();
            redoEdits.Clear();
            editRevision = nextEditRevision = 0;
            savedEditRevision = dirty ? -1 : 0;
        }

        private void UpdateEditCommands()
        {
            oUndo.IsEnabled = undoEdits.Count > 0;
            oRedo.IsEnabled = redoEdits.Count > 0;
        }

        private static void RememberEdit(List<(byte[] Data, long Revision)> history, byte[] data, long revision)
        {
            history.Add((data, revision));

            // Discard the oldest snapshots first. Undo and redo have independent budgets.
            const int maximumSnapshots = 20;
            const long maximumBytes = 64L * 1024 * 1024;
            long bytes = 0;
            foreach (var snapshot in history) bytes += snapshot.Data.Length;
            int discard = 0;
            while (history.Count - discard > maximumSnapshots || bytes > maximumBytes)
                bytes -= history[discard++].Data.Length;
            if (discard > 0) history.RemoveRange(0, discard);
        }

        internal async Task<bool> EditDocumentAsync(Func<OrganizationDocument, bool> change, string progress,
            string success, bool preserveView = true, Guid? moveDestination = null, bool replaceContents = false)
        {
            if (bBusy) return false;
            SetBusy(true, progress);
            try
            {
                byte[] before = null;
                byte[] after = null;
                OrganizationDocument candidate = null;
                OrgLevelConstruction.OrgLevel chart = null;
                var beforeMove = moveDestination.HasValue ? focusPath.FirstOrDefault() : null;
                bool changed = await Task.Run(() =>
                {
                    // Keep the current map available for Undo, including when an import starts with an empty copy.
                    before = OrganizationFile.Serialize(Document ?? OrganizationDocument.Create());
                    candidate = replaceContents ? OrganizationDocument.Create() : OrganizationFile.Deserialize(before);
                    if (!change(candidate)) return false;
                    // Every subsequent edit, Undo and save needs a serializable current revision.
                    after = OrganizationFile.Serialize(candidate);
                    if (OrganizationFile.MatchesSnapshot(after, before)) return false;
                    chart = candidate.ToChart(beforeMove);
                    return true;
                });
                if (!changed)
                {
                    oStatusText.Text = "No changes were made.";
                    return false;
                }
                RestoreCollapsedDepartments(chart);
                if (moveDestination.HasValue)
                    OrgLevelConstruction.Levels(chart).Single(level => level.DocumentId == moveDestination.Value)
                        .IsCollapsed = false;
                ShowOrganization(chart, refresh: preserveView, preserveView: preserveView,
                    reuseCards: beforeMove != null);
                RememberEdit(undoEdits, before, editRevision);
                redoEdits.Clear();
                editRevision = ++nextEditRevision;
                await FinishDocumentChangeAsync(candidate, success, after);
                return true;
            }
            catch (Exception exception)
            {
                ShowError(exception is ConfigurationErrorsException ?
                    "Invalid chart settings in StaffMap.exe.config. Review File → Attribute Map." :
                    "The change could not be completed. The current project is unchanged.", exception);
                return false;
            }
            finally { SetBusy(false); }
        }

        private void RestoreCollapsedDepartments(OrgLevelConstruction.OrgLevel chart)
        {
            if (oActiveOrgLevel == null) return;
            var collapsed = new HashSet<Guid>(OrgLevelConstruction.Levels(focusPath.FirstOrDefault() ?? oActiveOrgLevel)
                .Where(level => level.IsCollapsed).Select(level => level.DocumentId));
            SetCollapsedDepartments(chart, collapsed);
        }

        private static void SetCollapsedDepartments(OrgLevelConstruction.OrgLevel chart, HashSet<Guid> collapsed)
        {
            foreach (var level in OrgLevelConstruction.Levels(chart))
                level.IsCollapsed = collapsed.Contains(level.DocumentId);
        }

        internal async Task<bool> UndoEditAsync(bool redo = false)
        {
            var history = redo ? redoEdits : undoEdits;
            if (bBusy || Document == null || history.Count == 0) return false;
            SetBusy(true, redo ? "Redoing change..." : "Undoing change...");
            try
            {
                var snapshot = history[history.Count - 1];
                var (current, candidate, chart) = await Task.Run(() =>
                {
                    var saved = OrganizationFile.Serialize(Document);
                    var restored = OrganizationFile.Deserialize(snapshot.Data);
                    return (saved, restored, restored.ToChart());
                });
                RestoreCollapsedDepartments(chart);
                ShowOrganization(chart, refresh: true, preserveView: true);
                RememberEdit(redo ? undoEdits : redoEdits, current, editRevision);
                history.RemoveAt(history.Count - 1);
                editRevision = snapshot.Revision;
                await FinishDocumentChangeAsync(candidate, redo ? "Change redone." : "Change undone.", snapshot.Data);
                return true;
            }
            catch (Exception exception)
            {
                ShowError("The change could not be restored. The current project is unchanged.", exception);
                return false;
            }
            finally { SetBusy(false); }
        }

        private async void Undo_Click(object sender, RoutedEventArgs e) => await UndoEditAsync(sender == oRedo);

        private void CanUndoRedo(object sender, CanExecuteRoutedEventArgs e)
        {
            e.CanExecute = !bBusy && activeMove == null && !(e.OriginalSource is TextBoxBase) &&
                (e.Command == ApplicationCommands.Redo ? redoEdits : undoEdits).Count > 0;
            e.Handled = true;
        }

        private async void ExecuteUndoRedo(object sender, ExecutedRoutedEventArgs e)
        {
            e.Handled = true;
            await UndoEditAsync(e.Command == ApplicationCommands.Redo);
        }

        internal Task<bool> MoveChartItemAsync(ChartMove move, Guid targetId, Guid? managerId)
        {
            if (Document == null || !ReferenceEquals(move.Document, Document)) return Task.FromResult(false);
            return EditDocumentAsync(candidate => move.PositionId.HasValue ?
                candidate.MovePosition(move.PositionId.Value, move.DepartmentId, targetId, managerId) :
                candidate.MoveDepartment(move.DepartmentId, move.SourceParentId, targetId, managerId),
                "Moving...", "Move completed. Use Undo to reverse it.", moveDestination: targetId);
        }

        private static T Ancestor<T>(DependencyObject element) where T : DependencyObject
        {
            while (element != null)
            {
                if (element is T match) return match;
                element = element is Visual ? VisualTreeHelper.GetParent(element) :
                    LogicalTreeHelper.GetParent(element);
            }
            return null;
        }

        internal ChartMove GetDragSource(MouseButtonEventArgs e)
        {
            if (bBusy || Document == null || e.ClickCount != 1) return null;
            var source = e.OriginalSource as DependencyObject;
            if (Ancestor<ButtonBase>(source) != null) return null;
            var card = Ancestor<OrgLevelControl>(source);
            if (card == null || card.Organization.DocumentId == Guid.Empty) return null;
            var person = Ancestor<OrgIndividual>(source);
            if (person == null && !ReferenceEquals(Ancestor<Grid>(source), card.FindName("oOrgGrid")))
                return null;
            Guid parentId = card.ParentDepartment?.Organization.DocumentId ??
                (focusPath.Count > 1 ? focusPath[focusPath.Count - 2].DocumentId : Guid.Empty);
            if (person == null && (card.Organization.DocumentId == Document.RootDepartmentId || parentId == Guid.Empty))
                return null;
            return new ChartMove
            {
                Document = Document, DepartmentId = card.Organization.DocumentId, SourceParentId = parentId,
                PositionId = person?.UserStructSource.PositionId
            };
        }

        private bool PastDragThreshold(Point point) =>
            Math.Abs(point.X - dragStart.X) >= SystemParameters.MinimumHorizontalDragDistance ||
            Math.Abs(point.Y - dragStart.Y) >= SystemParameters.MinimumVerticalDragDistance;

        private bool StartDrag(MouseEventArgs e)
        {
            if (pendingMove == null) return false;
            if (!ReferenceEquals(pendingMove.Document, Document) || e.LeftButton != MouseButtonState.Pressed)
            {
                pendingMove = null;
                if (oCanvas.IsMouseCaptured) oCanvas.ReleaseMouseCapture();
                return false;
            }
            activeMove = pendingMove;
            pendingMove = null;
            oCanvas.ReleaseMouseCapture();
            dropAccepted = false;
            string previousStatus = oStatusText.Text;
            try
            {
                DragDrop.DoDragDrop(oCanvas, new DataObject("StaffMap.Move", "Move"), DragDropEffects.Move);
            }
            finally
            {
                activeMove = null;
                ClearDropTarget();
                if (!dropAccepted) oStatusText.Text = previousStatus;
            }
            e.Handled = true;
            return true;
        }

        private void ClearDropTarget()
        {
            if (dropOutline != null) AdornerLayer.GetAdornerLayer(dropOutline.AdornedElement)?.Remove(dropOutline);
            dropOutline = null;
            dropTarget = null;
        }

        private void Chart_DragLeave(object sender, DragEventArgs e) => ClearDropTarget();

        private void Chart_DragOver(object sender, DragEventArgs e)
        {
            e.Handled = true;
            e.Effects = DragDropEffects.None;
            if (bBusy || activeMove == null || !ReferenceEquals(activeMove.Document, Document)) return;
            if (sender == oScrollViewer && DateTime.UtcNow >= nextDragScroll)
            {
                const double edge = 28, step = 24;
                const int intervalMs = 60;
                nextDragScroll = DateTime.UtcNow.AddMilliseconds(intervalMs);
                Point point = e.GetPosition(oScrollViewer);
                if (point.X < edge) oScrollViewer.ScrollToHorizontalOffset(oScrollViewer.HorizontalOffset - step);
                else if (point.X > oScrollViewer.ViewportWidth - edge)
                    oScrollViewer.ScrollToHorizontalOffset(oScrollViewer.HorizontalOffset + step);
                if (point.Y < edge) oScrollViewer.ScrollToVerticalOffset(oScrollViewer.VerticalOffset - step);
                else if (point.Y > oScrollViewer.ViewportHeight - edge)
                    oScrollViewer.ScrollToVerticalOffset(oScrollViewer.VerticalOffset + step);
            }
            var source = e.OriginalSource as DependencyObject;
            var nested = Ancestor<OrgLevelNested>(source);
            var card = Ancestor<OrgLevelControl>(source) ?? nested?.OrgLevel;
            var person = Ancestor<OrgIndividual>(source);
            var breadcrumb = card == null ? Ancestor<Button>(source) : null;
            FrameworkElement target = (FrameworkElement)person ?? nested?.oMainBorder ??
                (FrameworkElement)card ?? breadcrumb;
            if (target == null || (card == null && !(breadcrumb?.Tag is int)))
            {
                ClearDropTarget();
                return;
            }

            // Reuse the validation result while the pointer stays over the same drop target.
            if (target != dropTarget)
            {
                ClearDropTarget();
                dropTarget = target;
                var destination = card?.Organization ?? focusPath[(int)breadcrumb.Tag];
                dropDepartment = destination.DocumentId;
                dropManager = person?.UserStructSource.PositionId;
                dropError = activeMove.TargetError(dropDepartment, dropManager);
                if (dropError == null)
                {
                    dropOutline = new DropOutline(target);
                    AdornerLayer.GetAdornerLayer(target)?.Add(dropOutline);
                }
                oStatusText.Text = dropError ?? "Drop to move this " +
                    (activeMove.PositionId.HasValue ? "position" : "organization and its subtree") +
                    " into " + destination.Caption +
                    (person == null ? ". Reporting lines stay unchanged." :
                        ". New manager: " + person.UserStructSource.NameText + ".");
            }
            if (dropError == null) e.Effects = DragDropEffects.Move;
        }

        private async void Chart_Drop(object sender, DragEventArgs e)
        {
            Chart_DragOver(sender, e);
            if (e.Effects != DragDropEffects.Move) return;
            var move = activeMove;
            Guid department = dropDepartment;
            Guid? manager = dropManager;
            dropAccepted = true;
            ClearDropTarget();
            await MoveChartItemAsync(move, department, manager);
        }
    }
}
