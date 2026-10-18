using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace ZapretGui.Controls;

public enum ActivityIndicatorKind { Ring, Dots, Pulse }

/// <summary>
/// Native WPF adaptations of svg-spinners (Utkarsh Verma, MIT): 90-ring-with-bg,
/// 3-dots-fade and pulse-rings-2. No browser, SVG script engine, or timer polling.
/// Animation clocks exist only while loaded, visible, active and the owner is active.
/// </summary>
public sealed class SvgActivityIndicator : UserControl
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(nameof(Kind),
        typeof(ActivityIndicatorKind), typeof(SvgActivityIndicator), new PropertyMetadata(ActivityIndicatorKind.Ring, OnKindChanged));
    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.Register(nameof(IsActive),
        typeof(bool), typeof(SvgActivityIndicator), new PropertyMetadata(true, OnActivityChanged));
    public static readonly DependencyProperty ReduceMotionProperty = DependencyProperty.Register(nameof(ReduceMotion),
        typeof(bool), typeof(SvgActivityIndicator), new PropertyMetadata(false, OnActivityChanged));
    private readonly Grid _surface = new() { Width = 24, Height = 24, IsHitTestVisible = false };
    private readonly List<(Animatable Target, DependencyProperty Property)> _clocks = [];
    private Window? _owner;
    private bool _isAnimating;

    public SvgActivityIndicator()
    {
        Focusable = false;
        Content = new Viewbox { Child = _surface, Stretch = Stretch.Uniform };
        RenderOptions.SetEdgeMode(this, EdgeMode.Unspecified);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += (_, _) => UpdateMotion();
        BuildVisuals();
    }

    public ActivityIndicatorKind Kind { get => (ActivityIndicatorKind)GetValue(KindProperty); set => SetValue(KindProperty, value); }
    public bool IsActive { get => (bool)GetValue(IsActiveProperty); set => SetValue(IsActiveProperty, value); }
    public bool ReduceMotion { get => (bool)GetValue(ReduceMotionProperty); set => SetValue(ReduceMotionProperty, value); }
    public bool IsAnimating => _isAnimating;
    private static void OnKindChanged(DependencyObject obj, DependencyPropertyChangedEventArgs _) => ((SvgActivityIndicator)obj).BuildVisuals();
    private static void OnActivityChanged(DependencyObject obj, DependencyPropertyChangedEventArgs _) => ((SvgActivityIndicator)obj).UpdateMotion();

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _owner = Window.GetWindow(this);
        if (_owner is not null) { _owner.Activated += OnOwnerActivity; _owner.Deactivated += OnOwnerActivity; }
        SystemParameters.StaticPropertyChanged += OnSystemPreference;
        Fx.MotionPreferenceChanged += OnGlobalMotionChanged;
        UpdateMotion();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_owner is not null) { _owner.Activated -= OnOwnerActivity; _owner.Deactivated -= OnOwnerActivity; }
        _owner = null;
        SystemParameters.StaticPropertyChanged -= OnSystemPreference;
        Fx.MotionPreferenceChanged -= OnGlobalMotionChanged;
        StopMotion();
    }

    private void OnOwnerActivity(object? sender, EventArgs e) => UpdateMotion();
    private void OnGlobalMotionChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.CheckAccess()) UpdateMotion();
        else if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(new Action(UpdateMotion));
    }
    private void OnSystemPreference(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SystemParameters.ClientAreaAnimation)) return;
        if (Dispatcher.CheckAccess()) UpdateMotion();
        else if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(new Action(UpdateMotion));
    }

    private void BuildVisuals()
    {
        StopMotion();
        _surface.Children.Clear();
        if (Kind == ActivityIndicatorKind.Ring)
        {
            AddPath("M12,1 A11,11 0 1 0 23,12 A11,11 0 0 0 12,1 Z M12,20 A8,8 0 1 1 20,12 A8,8 0 0 1 12,20 Z", .18);
            var head = AddPath("M10.14,1.16 A11,11 0 0 0 1.14,10.08 A1.59,1.59 0 0 0 2.46,12 A1.52,1.52 0 0 0 4.11,10.7 A8,8 0 0 1 10.77,4.09 A1.42,1.42 0 0 0 12,2.69 A1.57,1.57 0 0 0 10.14,1.16 Z", 1);
            head.RenderTransform = new RotateTransform(0, 12, 12);
        }
        else if (Kind == ActivityIndicatorKind.Dots)
        {
            for (var index = 0; index < 3; index++)
            {
                var dot = new Ellipse { Width = 6, Height = 6, HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(1 + 8 * index, 9, 0, 0), Opacity = .8 - index * .2 };
                dot.SetBinding(Shape.FillProperty, new System.Windows.Data.Binding(nameof(Foreground)) { Source = this });
                _surface.Children.Add(dot);
            }
        }
        else
        {
            for (var index = 0; index < 2; index++)
            {
                var ring = new Ellipse { Width = 22, Height = 22, StrokeThickness = 1.7,
                    Opacity = index == 0 ? .8 : .35, RenderTransform = new ScaleTransform(index == 0 ? .55 : .9, index == 0 ? .55 : .9, 12, 12) };
                ring.SetBinding(Shape.StrokeProperty, new System.Windows.Data.Binding(nameof(Foreground)) { Source = this });
                _surface.Children.Add(ring);
            }
        }
        UpdateMotion();
    }

    private System.Windows.Shapes.Path AddPath(string geometry, double opacity)
    {
        var shape = new System.Windows.Shapes.Path { Data = Geometry.Parse(geometry), Opacity = opacity };
        shape.SetBinding(Shape.FillProperty, new System.Windows.Data.Binding(nameof(Foreground)) { Source = this });
        _surface.Children.Add(shape);
        return shape;
    }

    private void UpdateMotion()
    {
        StopMotion();
        if (!IsLoaded || !IsVisible || !IsActive || ReduceMotion || Fx.ReducedMotion || !SystemParameters.ClientAreaAnimation || _owner?.IsActive == false) return;
        _isAnimating = true;
        if (Kind == ActivityIndicatorKind.Ring)
            Animate((RotateTransform)((Shape)_surface.Children[1]).RenderTransform, RotateTransform.AngleProperty, 0, 360, .9);
        else if (Kind == ActivityIndicatorKind.Dots)
        {
            for (var index = 0; index < 3; index++)
            {
                var dot = (Ellipse)_surface.Children[index];
                var animation = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(1.05), RepeatBehavior = RepeatBehavior.Forever };
                animation.KeyFrames.Add(new LinearDoubleKeyFrame(.25, KeyTime.FromTimeSpan(TimeSpan.Zero)));
                animation.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(.15 + .15 * index)), new SineEase { EasingMode = EasingMode.EaseInOut }));
                animation.KeyFrames.Add(new LinearDoubleKeyFrame(.25, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(.75 + .15 * index))));
                dot.BeginAnimation(OpacityProperty, animation);
                // UIElement is not Animatable; its clocks are removed separately in StopMotion.
            }
        }
        else
        {
            for (var index = 0; index < 2; index++)
            {
                var ring = (Ellipse)_surface.Children[index];
                var scale = (ScaleTransform)ring.RenderTransform;
                Animate(scale, ScaleTransform.ScaleXProperty, .12, 1, 1.2, index * .6);
                Animate(scale, ScaleTransform.ScaleYProperty, .12, 1, 1.2, index * .6);
                ring.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, TimeSpan.FromSeconds(1.2))
                    { BeginTime = TimeSpan.FromSeconds(index * .6), RepeatBehavior = RepeatBehavior.Forever });
            }
        }
    }

    private void Animate(Animatable target, DependencyProperty property, double from, double to, double seconds, double delay = 0)
    {
        target.BeginAnimation(property, new DoubleAnimation(from, to, TimeSpan.FromSeconds(seconds))
            { BeginTime = TimeSpan.FromSeconds(delay), RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = Kind == ActivityIndicatorKind.Ring ? null : new CubicEase { EasingMode = EasingMode.EaseOut } });
        _clocks.Add((target, property));
    }

    private void StopMotion()
    {
        foreach (var clock in _clocks) clock.Target.BeginAnimation(clock.Property, null);
        _clocks.Clear();
        _isAnimating = false;
        foreach (UIElement child in _surface.Children) child.BeginAnimation(OpacityProperty, null);
    }
}
