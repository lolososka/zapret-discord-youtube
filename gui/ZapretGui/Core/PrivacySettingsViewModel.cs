namespace ZapretGui.Core;

/// <summary>Explicit actions only; opening the page inspects, but never changes system settings.</summary>
public sealed class PrivacySettingsViewModel : ObservableObject, IDisposable
{
    private readonly PrivacyDnsController _dns;
    private readonly PrivacyBrowserController _browser;
    private readonly LocalPrivacySettings _local;
    private readonly Func<string, bool> _confirm;
    private readonly Func<string> _secretStatus;
    private readonly Action<string> _copy;
    private PrivacyDnsStatus? _dnsStatus;
    private PrivacyBrowserStatus? _chrome;
    private bool _busy;
    private bool _disposed;
    private bool _operationsBlocked;
    private int _providerIndex;
    private string _notice = "Настройки не меняются без подтверждения.";
    private string _secretText = "Не проверено";

    public PrivacySettingsViewModel(PrivacyDnsController dns, PrivacyBrowserController browser,
        LocalPrivacySettings local, Func<string, bool> confirm, Func<string> secretStatus, Action<string> copy)
    {
        _dns = dns;
        _browser = browser;
        _local = local;
        _confirm = confirm;
        _secretStatus = secretStatus;
        _copy = copy;
        RefreshCommand = new AsyncRelayCommand(RefreshAsync, () => CanAct);
        EnableDnsCommand = new AsyncRelayCommand(EnableDnsAsync, () => CanEnableDns);
        RestoreDnsCommand = new AsyncRelayCommand(RestoreDnsAsync, () => CanRestoreDns);
        EnableBrowserCommand = new AsyncRelayCommand(EnableBrowserAsync, () => CanEnableBrowser);
        RestoreBrowserCommand = new AsyncRelayCommand(RestoreBrowserAsync, () => CanRestoreBrowser);
        ToggleJournalCommand = new AsyncRelayCommand(ToggleJournalAsync, () => CanAct);
        CopyPolicyCommand = new RelayCommand(() =>
        {
            if (!CanAct) return;
            try { _copy("chrome://policy"); Notice = "Адрес скопирован. Откройте его в Chrome после перезапуска."; }
            catch { Notice = "Не удалось скопировать адрес."; }
        }, () => CanAct);
    }

    public AsyncRelayCommand RefreshCommand { get; }
    public AsyncRelayCommand EnableDnsCommand { get; }
    public AsyncRelayCommand RestoreDnsCommand { get; }
    public AsyncRelayCommand EnableBrowserCommand { get; }
    public AsyncRelayCommand RestoreBrowserCommand { get; }
    public AsyncRelayCommand ToggleJournalCommand { get; }
    public RelayCommand CopyPolicyCommand { get; }
    public bool IsBusy => _busy;
    private bool CanAct => !_disposed && !_operationsBlocked && !IsBusy;
    public bool CanEnableDns => CanAct && _dnsStatus?.CanApply == true;
    public bool CanRestoreDns => CanAct && _dnsStatus?.CanRestore == true;
    public bool CanSelectProvider => CanAct && _dnsStatus?.Owned != true;
    public bool CanEnableBrowser => CanAct && _chrome?.CanApply == true;
    public bool CanRestoreBrowser => CanAct && _chrome?.CanRestore == true;
    public string[] Providers { get; } = ["Cloudflare", "Quad9"];
    public int SelectedProviderIndex
    {
        get => _providerIndex;
        set { if (CanSelectProvider && value is 0 or 1) Set(ref _providerIndex, value); }
    }
    public string Notice { get => _notice; private set => Set(ref _notice, value); }
    public string DnsLabel => _dnsStatus?.State switch
    {
        PrivacyDnsState.Configured => "DoH настроен",
        PrivacyDnsState.Ready => "Не включён",
        PrivacyDnsState.Conflict => "Изменения заблокированы",
        PrivacyDnsState.RecoveryRequired => "Нужно восстановление",
        PrivacyDnsState.Unavailable => "Недоступен",
        _ => "Не проверено",
    };
    public string DnsAdapter => _dnsStatus?.Adapters.FirstOrDefault(a => a.Active)?.Name ?? "—";
    public string DnsDetail => _dnsStatus?.Message ?? "Нажмите «Проверить».";
    public string BrowserLabel => _chrome?.State switch
    {
        PrivacyBrowserConfigurationState.Configured => "Настроена · перезапустите Chrome",
        PrivacyBrowserConfigurationState.Available => "Не включена",
        PrivacyBrowserConfigurationState.Unsupported => "Недоступна",
        PrivacyBrowserConfigurationState.ExternallyManaged => "Внешнее управление",
        PrivacyBrowserConfigurationState.Conflict => "Конфликт настроек",
        PrivacyBrowserConfigurationState.Error => "Не удалось проверить",
        _ => "Не проверено",
    };
    public string BrowserDetail => _chrome?.Detail ?? "Нажмите «Проверить».";
    public bool PersistLogs => _local.PersistLogs;
    public string JournalLabel => PersistLogs ? "Запись включена" : "Только в памяти";
    public string JournalDetail => _local.ErrorMessage ?? _local.StatusText;
    public string SecretText { get => _secretText; private set => Set(ref _secretText, value); }

    public Task RefreshAsync() => RunAsync(async () =>
    {
        await InspectAsync();
        Notice = "Проверены настройки. Системные параметры не изменены.";
    });

    private async Task InspectAsync()
    {
        var dns = _dns.InspectAsync();
        var browser = Task.Run(() => _browser.Inspect(PrivacyBrowserKind.Chrome));
        await Task.WhenAll(dns, browser);
        SetDnsStatus(await dns);
        _chrome = await browser;
        SecretText = _secretStatus();
        RefreshBindings();
    }

    private Task EnableDnsAsync()
    {
        if (!CanEnableDns) return Task.CompletedTask;
        var adapter = _dnsStatus!.Adapters.SingleOrDefault(a => a.Active);
        if (adapter is null) return Task.CompletedTask;
        var provider = _providerIndex == 1 ? PrivacyDnsProvider.Quad9 : PrivacyDnsProvider.Cloudflare;
        if (!_confirm($"DNS адаптера «{adapter.Name}» будет заменён на {Providers[_providerIndex]} (IPv4 и включённый IPv6). " +
            "Windows будет использовать DoH без перехода на обычный DNS. При блокировке провайдера сайты могут перестать открываться. " +
            "Настройка останется после закрытия программы; вернуть прежний DNS можно здесь. " +
            "Провайдер увидит DNS-запросы; приложения со своим DNS не охватываются. Включить?")) return Task.CompletedTask;
        return RunAsync(async () =>
        {
            var result = await _dns.EnableAsync(adapter.Id, provider);
            SetDnsStatus(result.Status);
            Notice = result.Message;
            RefreshBindings();
        });
    }

    private Task RestoreDnsAsync()
    {
        if (!CanRestoreDns || !_confirm("Вернуть сохранённые настройки DNS этого адаптера? Чужие изменения не будут перезаписаны."))
            return Task.CompletedTask;
        return RunAsync(async () =>
        {
            var result = await _dns.RestoreAsync();
            SetDnsStatus(result.Status);
            Notice = result.Message;
            RefreshBindings();
        });
    }

    private Task EnableBrowserAsync()
    {
        if (!CanEnableBrowser || !_confirm(PrivacyBrowserController.ConsentNotice)) return Task.CompletedTask;
        return RunBrowserAsync(restore: false);
    }

    private Task RestoreBrowserAsync()
    {
        if (!CanRestoreBrowser || !_confirm("Убрать только настройку WebRTC, добавленную Zapret? Затем перезапустите Chrome."))
            return Task.CompletedTask;
        return RunBrowserAsync(restore: true);
    }

    private Task RunBrowserAsync(bool restore) => RunAsync(async () =>
    {
        var result = await Task.Run(() => restore
            ? _browser.Restore(PrivacyBrowserKind.Chrome, userConsented: true)
            : _browser.Apply(PrivacyBrowserKind.Chrome, userConsented: true));
        _chrome = result.Status;
        Notice = result.Message;
        RefreshBindings();
    });

    private Task ToggleJournalAsync() => RunAsync(async () =>
    {
        var desired = !_local.PersistLogs;
        var saved = await Task.Run(() => _local.ApplyPersistLogs(desired));
        Notice = saved ? (desired ? "Запись журнала включена." : "Запись журнала выключена. Старые файлы не удалены.")
            : _local.ErrorMessage ?? "Не удалось сохранить настройку журнала.";
        RefreshBindings();
    });

    private async Task RunAsync(Func<Task> action)
    {
        if (!CanAct) return;
        _busy = true;
        RefreshBindings();
        try { await action(); }
        catch { Notice = "Операция не завершена. Проверьте состояние; сохранённые снимки не удалены."; }
        finally { _busy = false; RefreshBindings(); }
    }

    private void RefreshBindings()
    {
        RaiseMany(nameof(IsBusy), nameof(CanEnableDns), nameof(CanRestoreDns), nameof(CanSelectProvider),
            nameof(CanEnableBrowser), nameof(CanRestoreBrowser), nameof(DnsLabel), nameof(DnsAdapter), nameof(DnsDetail),
            nameof(BrowserLabel), nameof(BrowserDetail), nameof(PersistLogs), nameof(JournalLabel), nameof(JournalDetail));
        foreach (var command in new[] { RefreshCommand, EnableDnsCommand, RestoreDnsCommand,
            EnableBrowserCommand, RestoreBrowserCommand, ToggleJournalCommand }) command.RaiseCanExecuteChanged();
        CopyPolicyCommand.RaiseCanExecuteChanged();
    }

    private void SetDnsStatus(PrivacyDnsStatus status)
    {
        _dnsStatus = status;
        if (status.Owned && status.Provider is { } provider)
        {
            _providerIndex = provider == PrivacyDnsProvider.Quad9 ? 1 : 0;
            Raise(nameof(SelectedProviderIndex));
        }
    }

    public void Dispose()
    {
        if (_disposed || IsBusy) return; // Window checks IsBusy before allowing a normal exit/update.
        _disposed = true;
        _dns.Dispose();
        RefreshBindings();
    }

    public void SetOperationsBlocked(bool blocked)
    {
        _operationsBlocked = blocked;
        RefreshBindings();
    }
}
