using System.Windows;
using System.Windows.Threading;

namespace ZapretGui.Controls;

/// <summary>Finishes an asynchronous, cancelled Closing event on a fresh dispatcher turn.</summary>
internal sealed class DeferredWindowClose
{
    private readonly Window _window;
    private bool _queued;
    private bool _closed;

    public DeferredWindowClose(Window window)
    {
        _window = window;
        window.Closed += OnClosed;
    }

    public bool TryQueue(Action beforeClose)
    {
        _window.Dispatcher.VerifyAccess();
        if (_queued || _closed || _window.Dispatcher.HasShutdownStarted) return false;
        _queued = true;
        // An await may complete inline while WPF still has its internal _isClosing flag.
        // Even when shutdown was synchronous, Close must run after Closing has returned.
        _window.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (_closed || _window.Dispatcher.HasShutdownStarted) return;
            beforeClose();
            _window.Close();
        }));
        return true;
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _closed = true;
        _window.Closed -= OnClosed;
    }
}
