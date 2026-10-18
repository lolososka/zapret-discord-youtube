using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace ZapretGui.Controls;

// The clean panel is unchanged at rest. A fading soft mask reveals a cached vector
// routing diagram behind the existing controls, without intercepting input.
public sealed class CursorRevealSurface : FrameworkElement
{
    private readonly CursorRevealTrail _trail = new();
    private readonly DrawingGroup _mask = new();
    private readonly DrawingBrush _maskBrush;
    private readonly DispatcherTimer _timer;
    private readonly RadialGradientBrush _softBrush;
    private DrawingGroup? _artwork;
    private Border? _scope;
    private Window? _window;
    private bool _loaded;
    private bool _maskHasInk;

    private static readonly DependencyProperty AccentSourceProperty = DependencyProperty.Register(
        "AccentSource", typeof(Brush), typeof(CursorRevealSurface), new PropertyMetadata(null, OnAccentChanged));

    public CursorRevealSurface()
    {
        IsHitTestVisible = false; Focusable = false; ClipToBounds = true;
        _softBrush = new RadialGradientBrush
        {
            GradientStops = new GradientStopCollection
            {
                new(Colors.White, 0), new(Color.FromArgb(225, 255, 255, 255), .42), new(Colors.Transparent, 1)
            }
        };
        _softBrush.Freeze();
        _maskBrush = new DrawingBrush(_mask)
        {
            ViewboxUnits = BrushMappingMode.Absolute, ViewportUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill
        };
        OpacityMask = _maskBrush;
        _timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(1000d / 30) };
        _timer.Tick += OnTick;
        Loaded += OnLoaded; Unloaded += OnUnloaded;
        SizeChanged += (_, _) => { ClearTrail(); RebuildArtwork(); };
        IsVisibleChanged += (_, _) => { if (!IsVisible) ClearTrail(); };
        SetResourceReference(AccentSourceProperty, "BrushAccentMid");
    }

    public bool IsAnimating => _timer.IsEnabled;
    public int ActiveMarks => _trail.Count;
    private static double Now => Stopwatch.GetTimestamp() * 1000d / Stopwatch.Frequency;
    private bool CanAnimate => _loaded && IsVisible && _window?.IsActive == true
        && _window.WindowState != WindowState.Minimized && Fx.CursorBackgroundEnabled
        && !Fx.ReducedMotion && SystemParameters.ClientAreaAnimation && (RenderCapability.Tier >> 16) >= 2;

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        if (_artwork is not null) drawingContext.DrawDrawing(_artwork);
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        if (_loaded) return;
        _loaded = true;
        for (DependencyObject? parent = VisualTreeHelper.GetParent(this); parent is not null; parent = VisualTreeHelper.GetParent(parent))
            if (parent is Border border) { _scope = border; break; }
        if (_scope is not null) { _scope.PreviewMouseMove += OnMove; _scope.MouseLeave += OnLeave; }
        _window = Window.GetWindow(this);
        if (_window is not null) _window.Deactivated += OnWindowDeactivated;
        Fx.MotionPreferenceChanged += OnPreferenceChanged;
        Fx.CursorBackgroundPreferenceChanged += OnPreferenceChanged;
        SystemParameters.StaticPropertyChanged += OnSystemPreferenceChanged;
        RenderCapability.TierChanged += OnPreferenceChanged;
        RebuildArtwork();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        _loaded = false;
        if (_scope is not null) { _scope.PreviewMouseMove -= OnMove; _scope.MouseLeave -= OnLeave; }
        if (_window is not null) _window.Deactivated -= OnWindowDeactivated;
        Fx.MotionPreferenceChanged -= OnPreferenceChanged;
        Fx.CursorBackgroundPreferenceChanged -= OnPreferenceChanged;
        SystemParameters.StaticPropertyChanged -= OnSystemPreferenceChanged;
        RenderCapability.TierChanged -= OnPreferenceChanged;
        _scope = null; _window = null; ClearTrail();
    }

    private void OnMove(object sender, MouseEventArgs args)
    {
        if (!CanAnimate) { if (_trail.Count > 0 || _timer.IsEnabled) ClearTrail(); return; }
        var point = args.GetPosition(this);
        _trail.Move(point.X, point.Y, ActualWidth, ActualHeight, Now);
        if (_trail.Count > 0 && !_timer.IsEnabled) { PaintMask(Now); _timer.Start(); }
        // Do not set Handled or capture the mouse: dial, scrolling and buttons keep their input.
    }

    private void OnLeave(object sender, MouseEventArgs args) => _trail.Leave();
    private void OnWindowDeactivated(object? sender, EventArgs args) => ClearTrail();
    private void OnPreferenceChanged(object? sender, EventArgs args)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(ClearTrail)); return; }
        ClearTrail();
    }
    private void OnSystemPreferenceChanged(object? sender, PropertyChangedEventArgs args) => OnPreferenceChanged(sender, args);
    private static void OnAccentChanged(DependencyObject owner, DependencyPropertyChangedEventArgs args) => ((CursorRevealSurface)owner).RebuildArtwork();

    private void OnTick(object? sender, EventArgs args)
    {
        if (!CanAnimate) { ClearTrail(); return; }
        var now = Now;
        _trail.Advance(now); PaintMask(now);
        if (_trail.Count == 0) _timer.Stop();
    }

    private void PaintMask(double now)
    {
        _maskHasInk = _trail.Count > 0;
        var radius = Math.Clamp(ActualWidth * .23, 100, 155);
        using var drawing = _mask.Open();
        // A fixed transparent extent prevents a moving brush from being stretched to fill the panel.
        drawing.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, Math.Max(1, ActualWidth), Math.Max(1, ActualHeight)));
        foreach (var mark in _trail.Marks)
        {
            drawing.PushOpacity(CursorRevealTrail.Opacity(mark, now));
            drawing.DrawEllipse(_softBrush, null, new Point(mark.X, mark.Y), radius, radius);
            drawing.Pop();
        }
    }

    private void ClearTrail()
    {
        var needsClear = _maskHasInk || _trail.Count > 0;
        _timer.Stop(); _trail.Clear();
        if (!needsClear) return;
        _maskHasInk = false;
        using var drawing = _mask.Open();
        drawing.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, Math.Max(1, ActualWidth), Math.Max(1, ActualHeight)));
    }

    private void RebuildArtwork()
    {
        if (_maskBrush is null || ActualWidth < 1 || ActualHeight < 1) return;
        var width = ActualWidth; var height = ActualHeight;
        _maskBrush.Viewbox = _maskBrush.Viewport = new Rect(0, 0, width, height);
        var accent = (GetValue(AccentSourceProperty) as SolidColorBrush)?.Color ?? Color.FromRgb(139, 87, 255);
        static SolidColorBrush Brush(Color color, byte alpha)
        {
            var brush = new SolidColorBrush(Color.FromArgb(alpha, color.R, color.G, color.B)); brush.Freeze(); return brush;
        }
        var route = new Pen(Brush(accent, 115), 1.15) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        var quiet = new Pen(Brush(accent, 38), .7);
        var nodes = Brush(accent, 165);
        var group = new DrawingGroup();
        using (var drawing = group.Open())
        {
            // Sparse registration dots and connected routes, deliberately not floating particles.
            var dots = Brush(accent, 35);
            for (double y = 22; y < height; y += 32)
                for (double x = 22; x < width; x += 32) drawing.DrawEllipse(dots, null, new Point(x, y), .75, .75);
            for (int index = 0; index < 9; index++)
            {
                var y = height * (.12 + index * .088);
                var left = index % 2 == 0;
                double Mirror(double x) => left ? x : width - x;
                var start = new Point(Mirror(-12), y);
                var corner = new Point(Mirror(width * (.16 + index % 3 * .032)), y);
                var end = new Point(Mirror(width * (.36 + index % 2 * .035)), y + (index % 3 - 1) * 42);
                var path = new StreamGeometry();
                using (var line = path.Open())
                {
                    line.BeginFigure(start, false, false); line.LineTo(corner, true, false);
                    line.LineTo(new Point(end.X - (left ? 30 : -30), end.Y), true, false); line.LineTo(end, true, false);
                }
                path.Freeze(); drawing.DrawGeometry(null, index % 3 == 0 ? quiet : route, path);
                drawing.DrawEllipse(null, route, end, 3.2, 3.2);
                drawing.DrawEllipse(nodes, null, new Point((start.X + corner.X) * .5, y), 1.7, 1.7);
            }
            var center = new Point(width * .5, height * .32);
            drawing.DrawEllipse(null, quiet, center, width * .315, width * .315);
            drawing.DrawEllipse(null, quiet, center, width * .335, width * .335);
        }
        group.Freeze(); _artwork = group; InvalidateVisual();
    }

    // Static rendering hook for the isolated preview assembly; never starts a clock or a service.
    internal void RenderPreviewTrail(Point[] points, bool animate = false)
    {
        ClearTrail(); var now = Now;
        for (int index = 0; index < points.Length; index++)
            _trail.Move(points[index].X, points[index].Y, ActualWidth, ActualHeight, now - (points.Length - index - 1) * 90);
        PaintMask(now);
        if (animate) _timer.Start();
    }

    internal void ClearPreviewTrail() => ClearTrail();
}
