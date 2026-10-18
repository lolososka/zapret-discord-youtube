using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ZapretGui.Controls;

public enum IconMotion { None, Lift, Spin, Bell, Pulse }

/// <summary>One-shot interactions on our existing vector icons; no state or layout changes.</summary>
public static class IconInteraction
{
    public static readonly DependencyProperty MotionProperty = DependencyProperty.RegisterAttached("Motion", typeof(IconMotion),
        typeof(IconInteraction), new PropertyMetadata(IconMotion.None, OnChanged));
    private static readonly DependencyProperty StateProperty = DependencyProperty.RegisterAttached("State", typeof(State), typeof(IconInteraction));
    public static IconMotion GetMotion(DependencyObject obj) => (IconMotion)obj.GetValue(MotionProperty);
    public static void SetMotion(DependencyObject obj, IconMotion value) => obj.SetValue(MotionProperty, value);
    private static void OnChanged(DependencyObject obj, DependencyPropertyChangedEventArgs e)
    {
        if (obj is not FrameworkElement element) return;
        (element.GetValue(StateProperty) as State)?.Dispose();
        element.SetValue(StateProperty, e.NewValue is IconMotion.None ? null : new State(element));
    }
    public static void Play(FrameworkElement element) => (element.GetValue(StateProperty) as State)?.Play();
    private sealed class State : IDisposable
    {
        private readonly FrameworkElement _element;
        private readonly RotateTransform _rotate = new();
        private readonly ScaleTransform _scale = new(1, 1);
        private readonly TranslateTransform _move = new();
        private readonly Transform _original;
        private readonly Point _originalOrigin;
        private ButtonBase? _button;
        private bool _attached;
        public State(FrameworkElement element)
        {
            _element = element; _original = element.RenderTransform; _originalOrigin = element.RenderTransformOrigin;
            var group = new TransformGroup(); group.Children.Add(_original); group.Children.Add(_scale); group.Children.Add(_rotate); group.Children.Add(_move);
            element.SetCurrentValue(UIElement.RenderTransformProperty, group); element.RenderTransformOrigin = new Point(.5, .5);
            element.Loaded += Loaded; element.Unloaded += Unloaded; element.IsVisibleChanged += Visible;
            if (element.IsLoaded) Attach();
        }
        private void Loaded(object sender, RoutedEventArgs e) => Attach();
        private void Attach()
        {
            if (_attached) return; _attached = true;
            Fx.MotionPreferenceChanged += Preference;
            for (DependencyObject? parent = _element; parent is not null; parent = VisualTreeHelper.GetParent(parent))
                if (parent is ButtonBase button) { _button = button; break; }
            if (_button is null) return;
            _button.MouseEnter += Interaction; _button.GotKeyboardFocus += Interaction;
        }
        private void Unloaded(object sender, RoutedEventArgs e) => Detach();
        private void Visible(object sender, DependencyPropertyChangedEventArgs e) { if (e.NewValue is false) Settle(); }
        private void Interaction(object sender, RoutedEventArgs e) => Play();
        private void Preference(object? sender, EventArgs e)
        {
            if (_element.Dispatcher.CheckAccess()) Settle();
            else if (!_element.Dispatcher.HasShutdownStarted) _element.Dispatcher.BeginInvoke(new Action(Settle));
        }
        public void Play()
        {
            Settle();
            if (!_element.IsLoaded || !_element.IsVisible || Fx.ReducedMotion || !SystemParameters.ClientAreaAnimation || _button?.IsEnabled == false) return;
            switch (GetMotion(_element))
            {
                case IconMotion.Spin: _rotate.BeginAnimation(RotateTransform.AngleProperty, Frames(0, 32, -10, 0)); break;
                case IconMotion.Bell: _rotate.BeginAnimation(RotateTransform.AngleProperty, Frames(0, -15, 12, 0)); break;
                case IconMotion.Pulse:
                    _scale.BeginAnimation(ScaleTransform.ScaleXProperty, Frames(1, 1.1, .98, 1));
                    _scale.BeginAnimation(ScaleTransform.ScaleYProperty, Frames(1, 1.1, .98, 1)); break;
                default: _move.BeginAnimation(TranslateTransform.YProperty, Frames(0, -2, -.5, 0)); break;
            }
        }
        private static DoubleAnimationUsingKeyFrames Frames(params double[] values)
        {
            var frames = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(420), FillBehavior = FillBehavior.Stop };
            for (var index = 0; index < values.Length; index++) frames.KeyFrames.Add(new EasingDoubleKeyFrame(values[index],
                KeyTime.FromPercent(index / (double)(values.Length - 1)), new SineEase { EasingMode = EasingMode.EaseInOut }));
            return frames;
        }
        private void Settle()
        {
            _rotate.BeginAnimation(RotateTransform.AngleProperty, null);
            _scale.BeginAnimation(ScaleTransform.ScaleXProperty, null); _scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            _move.BeginAnimation(TranslateTransform.YProperty, null);
        }
        private void Detach()
        {
            if (_attached) Fx.MotionPreferenceChanged -= Preference;
            _attached = false;
            if (_button is not null) { _button.MouseEnter -= Interaction; _button.GotKeyboardFocus -= Interaction; }
            _button = null; Settle();
        }
        public void Dispose()
        {
            Detach(); _element.Loaded -= Loaded; _element.Unloaded -= Unloaded; _element.IsVisibleChanged -= Visible;
            _element.SetCurrentValue(UIElement.RenderTransformProperty, _original); _element.RenderTransformOrigin = _originalOrigin;
        }
    }
}
