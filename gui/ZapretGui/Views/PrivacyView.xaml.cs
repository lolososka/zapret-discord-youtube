using System.Windows;
using System.Windows.Controls;
using ZapretGui.Core;

namespace ZapretGui.Views;

public partial class PrivacyView : UserControl, IDisposable
{
    private PrivacySettingsViewModel? _model;
    private bool _operationsBlocked;
    public bool IsBusy => _model?.IsBusy == true;
    public bool OperationsBlocked
    {
        get => _operationsBlocked;
        set
        {
            var resumeLoaded = _operationsBlocked && !value && IsLoaded && _model is null;
            _operationsBlocked = value;
            _model?.SetOperationsBlocked(value);
            if (resumeLoaded) OnLoaded(this, new RoutedEventArgs());
        }
    }

    public PrivacyView()
    {
        InitializeComponent();
        // Mock data can be supplied for rendering without evaluating any live singleton.
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (OperationsBlocked) return;
        if (DataContext is not null && DataContext is not AppState && _model is null) return;
        try
        {
            if (_model is null)
            {
                _model = new PrivacySettingsViewModel(PrivacyDnsController.CreateDefault(), PrivacyBrowserController.CreateDefault(),
                    LocalPrivacySettings.Instance,
                    text => MessageBox.Show(Window.GetWindow(this), text, "Приватность", MessageBoxButton.YesNo,
                        MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes,
                    () => TelegramProxy.Instance.SecretStorageStatusText, text => Clipboard.SetText(text));
                DataContext = _model;
            }
            if (!_model.IsBusy) await _model.RefreshAsync();
        }
        catch
        {
            var error = new TextBlock { Text = "Не удалось открыть настройки приватности. Изменения не выполнялись.",
                Margin = new Thickness(32, 24, 32, 24), TextWrapping = TextWrapping.Wrap };
            error.SetResourceReference(StyleProperty, "BodyTextStyle");
            Content = error;
        }
    }

    public void Dispose()
    {
        Loaded -= OnLoaded;
        _model?.Dispose();
    }
}
