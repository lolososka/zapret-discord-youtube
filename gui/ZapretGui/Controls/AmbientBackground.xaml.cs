using System.Windows;

namespace ZapretGui.Controls;

// Retains the existing host lifecycle contract, without drawing a gradient.
public partial class AmbientBackground : System.Windows.Controls.UserControl
{
    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.Register(
        nameof(IsActive), typeof(bool), typeof(AmbientBackground), new PropertyMetadata(false));

    public AmbientBackground()
    {
        InitializeComponent();
        Content = new PacketField();
    }

    public bool IsActive
    {
        get => (bool)GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }

    public void Pause() { }
    public void Resume() { }
}
