using System.Windows;
using System.Windows.Interop;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Ekrano_valdymas;

internal sealed class CoreLoadPlot : FrameworkElement
{
    private readonly DrawingGroup drawing = new();
    private readonly SolidColorBrush track = new(Color.FromArgb(124, 23, 25, 24));
    private readonly SolidColorBrush fill = new(Colors.LimeGreen);
    private ScaleTransform[] bars = [];
    private double[] targets = [];

    private Window? owner;
    private HwndSource? layer;
    private readonly DrawingVisual layerVisual = new();
    private Int32Rect previousBounds;

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

    internal CoreLoadPlot()
    {
        track.Freeze();
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) { SnapBars(); CloseLayer(); } else SyncLayer();
        };
        Loaded += (_, _) =>
        {
            owner = Window.GetWindow(this);
            if (owner != null)
            {
                owner.LocationChanged += OwnerChanged;
                owner.StateChanged += OwnerChanged;
            }
            LayoutUpdated += OwnerChanged;
            SyncLayer();
        };
        Unloaded += (_, _) =>
        {
            LayoutUpdated -= OwnerChanged;
            if (owner != null)
            {
                owner.LocationChanged -= OwnerChanged;
                owner.StateChanged -= OwnerChanged;
            }
            owner = null;
            SnapBars();
            CloseLayer();
        };
    }

    internal void Set(double[] samples, Brush color)
    {
        SyncLayer();
        Color next = color is SolidColorBrush solid ? solid.Color : Colors.LimeGreen;
        if (fill.Color != next) fill.Color = next;
        if (targets.Length != samples.Length)
        {
            targets = (double[])samples.Clone();
            Rebuild();
            return;
        }

        var period = TimeSpan.FromMilliseconds(ResourcePolicy.IsGame ? 500 : 100);
        for (int i = 0; i < samples.Length; i++)
        {
            if (targets[i] == samples[i]) continue;
            targets[i] = samples[i];
            if (bars.Length == 0) continue;
            var bar = bars[i];
            double previous = bar.ScaleY;
            double target = HeightRatio(samples[i]);
            bar.ScaleY = target;
            DoubleAnimation? animation = IsVisible && IsLoaded && previous != target
                ? new DoubleAnimation(previous, target, period) { FillBehavior = FillBehavior.Stop }
                : null;
            bar.BeginAnimation(ScaleTransform.ScaleYProperty, animation);
        }
    }

    private double HeightRatio(double percent) =>
        Math.Clamp(percent / 100, Math.Min(1, 2 / RenderSize.Height), 1);

    private void SnapBars()
    {
        foreach (var bar in bars) bar.BeginAnimation(ScaleTransform.ScaleYProperty, null);
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        Rebuild();
    }

    private void Rebuild()
    {
        SnapBars();
        bars = [];
        using var dc = drawing.Open();
        int count = targets.Length;
        double width = RenderSize.Width, height = RenderSize.Height;
        if (count == 0 || width <= 0 || height <= 0) return;
        double gap = count > 24 ? 2 : 3;
        if (count * 2 + (count - 1) * gap > width)
            gap = Math.Min(gap, width / (count * 3));
        double barWidth = (width - gap * (count - 1)) / count;
        bars = new ScaleTransform[count];
        for (int i = 0; i < count; i++)
        {
            var rect = new Rect(i * (barWidth + gap), 0, barWidth, height);
            dc.DrawRectangle(track, null, rect);
            bars[i] = new ScaleTransform(1, HeightRatio(targets[i]), 0, height);
            dc.PushTransform(bars[i]);
            dc.DrawRectangle(fill, null, rect);
            dc.Pop();
        }
    }

    private void OwnerChanged(object? sender, EventArgs e) => SyncLayer();

    private void SyncLayer()
    {
        if (owner == null || !IsVisible || owner.WindowState == WindowState.Minimized ||
            RenderSize.Width <= 0 || RenderSize.Height <= 0 || targets.Length == 0 ||
            PresentationSource.FromVisual(this) is not HwndSource source)
        {
            CloseLayer();
            return;
        }

        // Keep a clipped or transitioning tile inside the dashboard's own visual tree.
        Rect bounds = new(RenderSize);
        double opacity = 1;
        for (Visual? node = this; node != null; node = VisualTreeHelper.GetParent(node) as Visual)
        {
            opacity *= VisualTreeHelper.GetOpacity(node);
            if (node == this) continue;
            if (VisualTreeHelper.GetClip(node) is { } clip &&
                !clip.Bounds.Contains(TransformToAncestor(node).TransformBounds(bounds)))
            {
                CloseLayer();
                return;
            }
        }
        Point start = PointToScreen(new Point());
        Point end = PointToScreen(new Point(RenderSize.Width, RenderSize.Height));
        var rect = new Int32Rect((int)Math.Round(start.X), (int)Math.Round(start.Y),
            Math.Max(1,(int)Math.Round(end.X)-(int)Math.Round(start.X)),
            Math.Max(1,(int)Math.Round(end.Y)-(int)Math.Round(start.Y)));
        if (layer == null)
        {
            // Owned, click-through surface. Only this small surface is composed at animation speed.
            var parameters = new HwndSourceParameters("BlakiDeck CPU bars")
            {
                ParentWindow = source.Handle, WindowStyle = unchecked((int)0x80000000),
                ExtendedWindowStyle = 0x08000000 | 0x80 | 0x20, UsesPerPixelOpacity = true,
                PositionX = rect.X, PositionY = rect.Y, Width = rect.Width, Height = rect.Height
            };
            layer = new HwndSource(parameters);
            layer.CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
            using (var dc = layerVisual.RenderOpen()) dc.DrawDrawing(drawing);
            layer.RootVisual = layerVisual;
            InvalidateVisual();
        }
        if (rect != previousBounds)
        {
            SetWindowPos(layer.Handle, IntPtr.Zero, rect.X, rect.Y, rect.Width, rect.Height, 0x54);
            previousBounds = rect;
        }
        var dpi = layer.CompositionTarget.TransformToDevice;
        double sx = rect.Width / (dpi.M11 * RenderSize.Width);
        double sy = rect.Height / (dpi.M22 * RenderSize.Height);
        if (layerVisual.Transform is not ScaleTransform scale || scale.ScaleX != sx || scale.ScaleY != sy)
            layerVisual.Transform = new ScaleTransform(sx, sy);
        if (layerVisual.Opacity != opacity) layerVisual.Opacity = opacity;
    }

    private void CloseLayer()
    {
        if (layer == null) return;
        var old = layer;
        layer = null;
        old.RootVisual = null;
        old.Dispose();
        previousBounds = default;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (layer == null) dc.DrawDrawing(drawing);
    }
}
