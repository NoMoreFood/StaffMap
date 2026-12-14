using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace StaffMap
{
    internal sealed class BusyAnimation : ProgressBar
    {
        private HostVisual host;
        private Dispatcher animationDispatcher;
        private DrawingVisual drawing;
        private TranslateTransform offset;

        public BusyAnimation()
        {
            Template = new ControlTemplate(typeof(ProgressBar));
            Loaded += (sender, args) => StartRendering();
            Unloaded += (sender, args) => StopRendering();
            IsVisibleChanged += (sender, args) => UpdateAnimation();
            SizeChanged += (sender, args) => UpdateAnimation();
        }

        protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
        {
            base.OnPropertyChanged(e);
            if (e.Property == IsIndeterminateProperty || e.Property == ForegroundProperty) UpdateAnimation();
        }

        protected override AutomationPeer OnCreateAutomationPeer() => new BusyAnimationPeer(this);

        private sealed class BusyAnimationPeer : ProgressBarAutomationPeer
        {
            public BusyAnimationPeer(BusyAnimation owner) : base(owner) { }
            protected override bool IsControlElementCore() => ((BusyAnimation)Owner).IsIndeterminate;
            protected override bool IsContentElementCore() => IsControlElementCore();
        }

        protected override int VisualChildrenCount => host == null ? 0 : 1;
        protected override Size MeasureOverride(Size availableSize) => new Size();
        protected override Size ArrangeOverride(Size finalSize) => finalSize;

        protected override Visual GetVisualChild(int index)
        {
            if (index != 0 || host == null) throw new ArgumentOutOfRangeException(nameof(index));
            return host;
        }

        private void StartRendering()
        {
            if (animationDispatcher != null) return;
            host = new HostVisual();
            AddVisualChild(host);
            var targetHost = host;
            var ready = new TaskCompletionSource<Dispatcher>();

            // WPF chart construction owns the window thread; the animation must keep its own clock ticking.
            var thread = new Thread(() =>
            {
                try
                {
                    using (var target = new VisualTarget(targetHost))
                    {
                        drawing = new DrawingVisual();
                        offset = new TranslateTransform();
                        target.RootVisual = drawing;
                        ready.SetResult(Dispatcher.CurrentDispatcher);
                        Dispatcher.Run();
                    }
                }
                catch (Exception exception)
                {
                    ready.TrySetException(exception);
                    Trace.WriteLine(exception);
                }
                finally
                {
                    if (!Dispatcher.CurrentDispatcher.HasShutdownStarted) Dispatcher.CurrentDispatcher.InvokeShutdown();
                }
            }) { IsBackground = true, Name = "Graph Busy Animation" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            animationDispatcher = ready.Task.GetAwaiter().GetResult();
            UpdateAnimation();
        }

        private void UpdateAnimation()
        {
            if (animationDispatcher == null) return;
            Size size = RenderSize;
            bool visible = IsVisible && IsIndeterminate && size.Width > 0 && size.Height > 0;
            Brush brush = Foreground.CloneCurrentValue();
            brush.Freeze();
            var visual = drawing;
            var movement = offset;
            animationDispatcher.BeginInvoke(new Action(() =>
            {
                movement.BeginAnimation(TranslateTransform.XProperty, null);
                using (var context = visual.RenderOpen())
                {
                    if (!visible) return;
                    context.PushClip(new RectangleGeometry(new Rect(size)));
                    context.PushTransform(movement);
                    context.DrawRoundedRectangle(brush, null,
                        new Rect(0, 0, size.Width / 3, size.Height), size.Height / 2, size.Height / 2);
                }
                movement.BeginAnimation(TranslateTransform.XProperty,
                    new DoubleAnimation(-size.Width / 3, size.Width, TimeSpan.FromSeconds(1))
                    { RepeatBehavior = RepeatBehavior.Forever });
            }));
        }

        private void StopRendering()
        {
            var dispatcher = animationDispatcher;
            animationDispatcher = null;
            var previousHost = host;
            host = null;
            if (previousHost != null) RemoveVisualChild(previousHost);
            dispatcher?.BeginInvokeShutdown(DispatcherPriority.Send);
            drawing = null;
            offset = null;
        }
    }
}
