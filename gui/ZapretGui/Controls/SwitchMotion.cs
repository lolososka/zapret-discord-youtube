using System.ComponentModel;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ZapretGui.Controls;

/// <summary>Finite, interruptible motion for the standard accessible WPF ToggleButton.</summary>
public static class SwitchMotion
{
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(SwitchMotion), new PropertyMetadata(false, OnEnabledChanged));
    private static readonly DependencyProperty StateProperty = DependencyProperty.RegisterAttached(
        "State", typeof(State), typeof(SwitchMotion));

    public static bool GetEnabled(DependencyObject owner) => (bool)owner.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject owner, bool value) => owner.SetValue(EnabledProperty, value);

    private static void OnEnabledChanged(DependencyObject owner, DependencyPropertyChangedEventArgs args)
    {
        if (owner is not ToggleButton button) return;
        (button.GetValue(StateProperty) as State)?.Dispose();
        button.ClearValue(StateProperty);
        if (args.NewValue is true) button.SetValue(StateProperty, new State(button));
    }

    private sealed class State : IDisposable
    {
        private readonly ToggleButton _button;
        private readonly DependencyPropertyDescriptor _pressed = DependencyPropertyDescriptor.FromProperty(ButtonBase.IsPressedProperty, typeof(ToggleButton));
        private readonly DependencyPropertyDescriptor _template = DependencyPropertyDescriptor.FromProperty(System.Windows.Controls.Control.TemplateProperty, typeof(ToggleButton));
        private bool _loaded;
        private int _generation;
        private TranslateTransform? _shift;
        private ScaleTransform? _scale;
        private FrameworkElement? _onTrack, _onThumb, _hover;

        public State(ToggleButton button)
        {
            _button = button;
            button.Loaded += OnLoaded; button.Unloaded += OnUnloaded;
            if (button.IsLoaded) Attach();
        }

        private void OnLoaded(object sender, RoutedEventArgs args) => Attach();
        private void OnUnloaded(object sender, RoutedEventArgs args) => Detach();

        private void Attach()
        {
            if (_loaded) return;
            _loaded = true;
            _button.Checked += OnChecked; _button.Unchecked += OnChecked; _button.Indeterminate += OnChecked;
            _button.IsVisibleChanged += OnVisibleChanged; _button.IsEnabledChanged += OnVisibleChanged;
            _button.MouseEnter += OnMouse; _button.MouseLeave += OnMouse;
            _pressed.AddValueChanged(_button, OnPressed); _template.AddValueChanged(_button, OnTemplate);
            Fx.MotionPreferenceChanged += OnPreference;
            SystemParameters.StaticPropertyChanged += OnSystemPreference;
            FindParts(); Apply(false);
        }

        private void FindParts()
        {
            _button.ApplyTemplate();
            object? Part(string name) => _button.Template?.FindName(name, _button);
            _shift = Part("SwitchShift") as TranslateTransform;
            _scale = Part("SwitchScale") as ScaleTransform;
            _onTrack = Part("SwitchTrackOn") as FrameworkElement;
            _onThumb = Part("SwitchThumbOn") as FrameworkElement;
            _hover = Part("SwitchHover") as FrameworkElement;
        }

        private void OnChecked(object sender, RoutedEventArgs args)
        {
            if (args.OriginalSource == _button) Apply(true);
        }
        private void OnMouse(object sender, System.Windows.Input.MouseEventArgs args) => Apply(true);
        private void OnPressed(object? sender, EventArgs args) => Apply(true);
        private void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs args) => Apply(false);
        private void OnPreference(object? sender, EventArgs args)
        {
            if (_button.Dispatcher.CheckAccess()) Apply(false);
            else _button.Dispatcher.BeginInvoke(new Action(() => Apply(false)));
        }
        private void OnSystemPreference(object? sender, PropertyChangedEventArgs args) => OnPreference(sender, args);
        private void OnTemplate(object? sender, EventArgs args)
        {
            Stop(); FindParts(); Apply(false);
        }

        private void Apply(bool animate)
        {
            if (!_loaded) return;
            var generation = ++_generation;
            animate &= _button.IsVisible && _button.IsEnabled && !Fx.ReducedMotion && SystemParameters.ClientAreaAnimation;
            var on = _button.IsChecked == true;
            Move(_shift, TranslateTransform.XProperty, on ? 20 : 0, animate, generation);
            Move(_onTrack, UIElement.OpacityProperty, on ? 1 : 0, animate, generation);
            Move(_onThumb, UIElement.OpacityProperty, on ? 1 : 0, animate, generation);
            Move(_hover, UIElement.OpacityProperty, _button.IsMouseOver && _button.IsEnabled ? 1 : 0, animate, generation);
            Move(_scale, ScaleTransform.ScaleXProperty, _button.IsPressed ? .9 : 1, animate, generation);
            Move(_scale, ScaleTransform.ScaleYProperty, _button.IsPressed ? .9 : 1, animate, generation);
        }

        private void Move(DependencyObject? target, DependencyProperty property, double value, bool animate, int generation)
        {
            if (target is null) return;
            double current = (double)target.GetValue(property);
            if (target is IAnimatable clock) clock.BeginAnimation(property, null);
            target.SetValue(property, value);
            if (!animate || Math.Abs(current - value) < .0001 || target is not IAnimatable animated) return;
            var motion = new DoubleAnimation(current, value, TimeSpan.FromMilliseconds(260))
            {
                EasingFunction = new QuinticEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop
            };
            motion.Completed += (_, _) => { if (_generation == generation) animated.BeginAnimation(property, null); };
            animated.BeginAnimation(property, motion, HandoffBehavior.SnapshotAndReplace);
        }

        private void Stop()
        {
            _generation++;
            foreach (var pair in new (DependencyObject? Target, DependencyProperty Property)[]
            {
                (_shift, TranslateTransform.XProperty), (_scale, ScaleTransform.ScaleXProperty), (_scale, ScaleTransform.ScaleYProperty),
                (_onTrack, UIElement.OpacityProperty), (_onThumb, UIElement.OpacityProperty), (_hover, UIElement.OpacityProperty)
            }) if (pair.Target is IAnimatable animated) animated.BeginAnimation(pair.Property, null);
        }

        private void Detach()
        {
            if (!_loaded) return;
            Apply(false); Stop(); _loaded = false;
            _button.Checked -= OnChecked; _button.Unchecked -= OnChecked; _button.Indeterminate -= OnChecked;
            _button.IsVisibleChanged -= OnVisibleChanged; _button.IsEnabledChanged -= OnVisibleChanged;
            _button.MouseEnter -= OnMouse; _button.MouseLeave -= OnMouse;
            _pressed.RemoveValueChanged(_button, OnPressed); _template.RemoveValueChanged(_button, OnTemplate);
            Fx.MotionPreferenceChanged -= OnPreference; SystemParameters.StaticPropertyChanged -= OnSystemPreference;
            _shift = null; _scale = null; _onTrack = null; _onThumb = null; _hover = null;
        }

        public void Dispose()
        {
            Detach(); _button.Loaded -= OnLoaded; _button.Unloaded -= OnUnloaded;
        }
    }
}
