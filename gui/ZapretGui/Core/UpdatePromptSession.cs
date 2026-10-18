namespace ZapretGui.Core;

/// <summary>
/// Consent-only preparation lifetime. Opening a prompt does not fetch or install
/// anything; cancellation wins even if a preparer returns success afterwards.
/// </summary>
public sealed class UpdatePromptSession : IDisposable
{
    private readonly object _gate = new();
    private readonly Func<IProgress<double>, CancellationToken, Task<UpdatePreparation>> _prepare;
    private readonly Action<UpdatePreparation>? _discard;
    private CancellationTokenSource? _cancellation;
    private Task<UpdatePreparation>? _operation;
    private bool _busy;
    private bool _cancelled;
    private bool _disposed;

    public UpdatePromptSession(
        Func<IProgress<double>, CancellationToken, Task<UpdatePreparation>> prepare,
        Action<UpdatePreparation>? discardPrepared = null)
    {
        _prepare = prepare ?? throw new ArgumentNullException(nameof(prepare));
        _discard = discardPrepared;
    }

    public bool IsBusy { get { lock (_gate) return _busy; } }
    public bool CancellationRequested { get { lock (_gate) return _cancelled; } }
    public Task Settled { get { lock (_gate) return _operation ?? Task.CompletedTask; } }

    public Task<UpdatePreparation> StartAsync(IProgress<double> progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_busy) return _operation!;
            _cancellation = new CancellationTokenSource();
            _cancelled = false;
            _busy = true;
            _operation = RunAsync(progress, _cancellation);
            return _operation;
        }
    }

    public void Cancel()
    {
        CancellationTokenSource? cancellation;
        lock (_gate)
        {
            _cancelled = true;
            cancellation = _cancellation;
        }
        try { cancellation?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    public void Dispose()
    {
        lock (_gate) _disposed = true;
        Cancel();
    }

    private async Task<UpdatePreparation> RunAsync(
        IProgress<double> progress,
        CancellationTokenSource cancellation)
    {
        // Defer the factory until StartAsync has recorded the operation. This also
        // keeps synchronously completed injected factories within the same guard.
        await Task.Yield();
        UpdatePreparation result;
        try
        {
            cancellation.Token.ThrowIfCancellationRequested();
            result = await _prepare(progress, cancellation.Token).ConfigureAwait(false);
            if (result is null)
                result = new UpdatePreparation(false, "Не удалось подготовить обновление.");
        }
        catch (OperationCanceledException)
        {
            result = new UpdatePreparation(false, "Обновление отменено.");
        }
        catch
        {
            // Delegate exceptions are not a safe place to expose local paths,
            // credentials or unrestricted exception text to a notification.
            result = new UpdatePreparation(false, "Не удалось загрузить обновление. Попробуйте ещё раз.");
        }

        bool reject;
        lock (_gate)
        {
            reject = _disposed || _cancelled || cancellation.IsCancellationRequested;
            _busy = false;
            _cancellation = null;
        }
        cancellation.Dispose();

        if (reject || !IsValidatedPreparation(result))
        {
            if (result.Success)
            {
                try { _discard?.Invoke(result); }
                catch { /* A rejected result must never turn into an accepted update. */ }
            }
            if (reject) return new UpdatePreparation(false, "Обновление отменено.");
            if (result.Success)
                return new UpdatePreparation(false, "Пакет не прошёл проверку. Обновление не применено.");
        }
        return result;
    }

    public static bool IsValidatedPreparation(UpdatePreparation? preparation) =>
        preparation is { Success: true, Release: not null }
        && !string.IsNullOrWhiteSpace(preparation.PlanPath)
        && preparation.PlanSha256 is { Length: 64 } hash
        && hash.All(char.IsAsciiHexDigit);

    public static double DownloadProgress(double value) =>
        double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;

    public static string DisplayText(string? text, string fallback, int maximumLength = 480)
    {
        if (string.IsNullOrWhiteSpace(text)) return fallback;
        var safe = new string(text.Where(character => !char.IsControl(character)).ToArray()).Trim();
        if (safe.Length == 0) return fallback;
        return safe.Length <= maximumLength ? safe : safe[..maximumLength] + "…";
    }
}
