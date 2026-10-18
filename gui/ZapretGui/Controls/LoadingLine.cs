using System.Windows;
using System.ComponentModel;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ZapretGui.Controls;

/// <summary>Width-independent activity line. No hard-coded sweep end coordinate.</summary>
public sealed class LoadingLine : FrameworkElement
{
    private static readonly DependencyProperty PhaseProperty = DependencyProperty.Register(
        "Phase", typeof(double), typeof(LoadingLine), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));
    private readonly Brush _track = Brushes.DimGray;
    private Window? _owner;
    public LoadingLine()
    {
        Height = 2; IsHitTestVisible = false; ClipToBounds = true;
        Loaded += (_, _) =>
        {
            _owner = Window.GetWindow(this);
            if (_owner is not null) { _owner.Activated += OnActivity; _owner.Deactivated += OnActivity; _owner.StateChanged += OnActivity; }
            Fx.MotionPreferenceChanged += OnActivity;
            SystemParameters.StaticPropertyChanged += OnSystem;
            Refresh();
        };
        Unloaded += (_, _) =>
        {
            BeginAnimation(PhaseProperty, null);
            Fx.MotionPreferenceChanged -= OnActivity;
            SystemParameters.StaticPropertyChanged -= OnSystem;
            if (_owner is not null) { _owner.Activated -= OnActivity; _owner.Deactivated -= OnActivity; _owner.StateChanged -= OnActivity; }
            _owner = null;
        };
        IsVisibleChanged += (_, _) => Refresh();
    }
    private void OnSystem(object? sender, PropertyChangedEventArgs e)
    { if (e.PropertyName == nameof(SystemParameters.ClientAreaAnimation)) OnActivity(sender, EventArgs.Empty); }
    private void OnActivity(object? sender, EventArgs e)
    {
        if (Dispatcher.CheckAccess()) Refresh();
        else if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(new Action(Refresh));
    }
    private void Refresh()
    {
        BeginAnimation(PhaseProperty, null);
        if (!IsLoaded || !IsVisible || Fx.ReducedMotion || !SystemParameters.ClientAreaAnimation ||
            _owner?.IsActive == false || _owner?.WindowState == WindowState.Minimized) return;
        var animation = new DoubleAnimation(0, 1, TimeSpan.FromSeconds(1.15)) { RepeatBehavior = RepeatBehavior.Forever };
        Timeline.SetDesiredFrameRate(animation, 60);
        BeginAnimation(PhaseProperty, animation);
    }
    protected override void OnRender(DrawingContext dc)
    {
        dc.PushOpacity(.18); dc.DrawRectangle(_track, null, new Rect(RenderSize)); dc.Pop();
        var width = ActualWidth;
        var length = width * .22;
        var phase = (double)GetValue(PhaseProperty);
        if (Fx.ReducedMotion || !SystemParameters.ClientAreaAnimation)
        { dc.DrawRectangle(Brushes.WhiteSmoke, null, new Rect(RenderSize)); return; }
        dc.DrawRectangle(Brushes.WhiteSmoke, null, new Rect(-length + phase * (width + length), 0, length, ActualHeight));
    }
}
