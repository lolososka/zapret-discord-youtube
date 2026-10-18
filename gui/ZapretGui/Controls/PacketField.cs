using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace ZapretGui.Controls;

/// <summary>
/// Native, bounded particle lattice inspired by tsParticles' interaction demos.
/// No web view, images, blur, particle controls or per-frame layout invalidations.
/// </summary>
public sealed class PacketField : FrameworkElement
{
    private readonly Point[] _points = new Point[180];
    private readonly Vector[] _offsets = new Vector[180];
    private readonly Brush _dots;
    private readonly Pen _links;
    private Window? _owner;
    private Point? _cursor;
    private TimeSpan _lastFrame;
    private double _nextFrameSeconds;
    private bool _listening;
    private int _count;
    public bool IsRendering => _listening;
    public const int FrameRateLimit = 60;

    public PacketField()
    {
        IsHitTestVisible = false;
        Focusable = false;
        _dots = new SolidColorBrush(Color.FromArgb(28, 230, 230, 230)); _dots.Freeze();
        _links = new Pen(new SolidColorBrush(Color.FromArgb(16, 230, 230, 230)), .7); _links.Freeze();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        SizeChanged += (_, _) => { Rebuild(); InvalidateVisual(); };
        IsVisibleChanged += (_, _) => Refresh();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _owner = Window.GetWindow(this);
        if (_owner is not null)
        {
            _owner.PreviewMouseMove += OnMouse;
            _owner.MouseLeave += OnLeave;
            _owner.Activated += OnActivity;
            _owner.Deactivated += OnActivity;
            _owner.StateChanged += OnActivity;
        }
        Fx.MotionPreferenceChanged += OnPreference;
        Fx.CursorBackgroundPreferenceChanged += OnPreference;
        SystemParameters.StaticPropertyChanged += OnSystem;
        Rebuild(); Refresh();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        Stop();
        if (_owner is not null)
        {
            _owner.PreviewMouseMove -= OnMouse; _owner.MouseLeave -= OnLeave;
            _owner.Activated -= OnActivity; _owner.Deactivated -= OnActivity; _owner.StateChanged -= OnActivity;
        }
        _owner = null; _cursor = null;
        Fx.MotionPreferenceChanged -= OnPreference;
        Fx.CursorBackgroundPreferenceChanged -= OnPreference;
        SystemParameters.StaticPropertyChanged -= OnSystem;
        Array.Clear(_offsets);
    }

    private void Rebuild()
    {
        _count = 0;
        var step = Math.Max(56, Math.Sqrt(Math.Max(1, ActualWidth * ActualHeight) / 160));
        for (double y = 28; y < ActualHeight && _count < _points.Length; y += step)
            for (double x = 28; x < ActualWidth && _count < _points.Length; x += step)
                _points[_count++] = new Point(x, y);
        Array.Clear(_offsets);
    }

    private void OnMouse(object sender, MouseEventArgs e)
    {
        var point = e.GetPosition(this);
        _cursor = new Rect(RenderSize).Contains(point) ? point : null;
        Refresh();
    }
    private void OnLeave(object sender, MouseEventArgs e) { _cursor = null; Refresh(); }
    private void OnActivity(object? sender, EventArgs e) => Refresh();
    private void OnSystem(object? sender, PropertyChangedEventArgs e)
    { if (e.PropertyName == nameof(SystemParameters.ClientAreaAnimation)) OnPreference(sender, EventArgs.Empty); }
    private void OnPreference(object? sender, EventArgs e)
    {
        if (!Dispatcher.CheckAccess()) { if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(new Action(Refresh)); return; }
        Refresh();
    }

    private bool CanAnimate => IsLoaded && IsVisible && Fx.CursorBackgroundEnabled && !Fx.ReducedMotion &&
        SystemParameters.ClientAreaAnimation && (RenderCapability.Tier >> 16) >= 2 &&
        _owner?.IsActive == true && _owner.WindowState != WindowState.Minimized;

    private void Refresh()
    {
        if (!CanAnimate)
        {
            Stop(); _cursor = null; Array.Clear(_offsets); InvalidateVisual(); return;
        }
        if (_listening || !_cursor.HasValue && !_offsets.Any(v => v.LengthSquared > .01)) return;
        _lastFrame = TimeSpan.Zero;
        _nextFrameSeconds = 0;
        CompositionTarget.Rendering += OnFrame; _listening = true;
    }
    private void Stop()
    { if (_listening) CompositionTarget.Rendering -= OnFrame; _listening = false; _lastFrame = TimeSpan.Zero; _nextFrameSeconds = 0; }

    private void OnFrame(object? sender, EventArgs e)
    {
        if (!CanAnimate) { Refresh(); return; }
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (now.TotalSeconds + .0005 < _nextFrameSeconds) return;
        var dt = _lastFrame == TimeSpan.Zero ? 1d / 60 : Math.Clamp((now - _lastFrame).TotalSeconds, .001, .05);
        _lastFrame = now;
        _nextFrameSeconds = Math.Max(_nextFrameSeconds + 1d / FrameRateLimit, now.TotalSeconds);
        var moving = Step(dt);
        InvalidateVisual();
        // A stationary cursor leaves the lattice at rest; resume on the next input event.
        if (!moving) Stop();
    }

    internal void SetPreviewPointer(Point? point) => _cursor = point;
    internal int ParticleCount => _count;
    internal bool Step(double dt)
    {
        var blend = 1 - Math.Exp(-12 * Math.Clamp(dt, .001, .05));
        var moving = false;
        for (int i = 0; i < _count; i++)
        {
            var target = new Vector();
            if (_cursor is Point cursor)
            {
                var delta = cursor - _points[i];
                var distance = delta.Length;
                if (distance is > 1 and < 210)
                    target = delta / distance * (22 * Math.Pow(1 - distance / 210, 2));
            }
            _offsets[i] += (target - _offsets[i]) * blend;
            moving |= (target - _offsets[i]).LengthSquared > .01;
        }
        return moving;
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (!Fx.CursorBackgroundEnabled) return;
        for (int i = 0; i < _count; i++)
        {
            var point = _points[i] + _offsets[i];
            dc.DrawEllipse(_dots, null, point, 1, 1);
            if (_cursor is Point cursor && (cursor - point).LengthSquared < 140 * 140)
                dc.DrawLine(_links, point, cursor);
        }
    }
}
