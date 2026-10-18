using System.Windows;
using System.Windows.Threading;
using ZapretGui.Controls;

namespace ZapretGui.Smoke;

internal static class WindowCloseSmoke
{
    public static async Task<int> RunAsync()
    {
        var result = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.UnhandledException += (_, e) => { result.TrySetException(e.Exception); e.Handled = true; dispatcher.BeginInvokeShutdown(DispatcherPriority.Send); };
            dispatcher.BeginInvoke(new Action(async () =>
            {
                try { result.TrySetResult(await CheckWindowsAsync()); }
                catch (Exception ex) { result.TrySetException(ex); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            }));
            Dispatcher.Run();
        }) { IsBackground = true, Name = "Isolated WPF close regression" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return await result.Task.WaitAsync(TimeSpan.FromSeconds(20));
    }

    private static async Task<int> CheckWindowsAsync()
    {
        int checks = 0;
        void Check(bool condition, string message) { checks++; if (!condition) throw new InvalidOperationException(message); }
        Window MakeWindow() => new()
        {
            Width = 64, Height = 64, Left = -20000, Top = -20000,
            ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual
        };

        // Positive control: the old inline Close really does fail on the native WPF window.
        var control = MakeWindow();
        bool reentrantRejected = false;
        System.ComponentModel.CancelEventHandler oldHandler = (_, e) =>
        {
            e.Cancel = true;
            try { control.Close(); }
            catch (InvalidOperationException) { reentrantRejected = true; }
        };
        control.Closing += oldHandler;
        control.Show(); control.Close();
        Check(reentrantRejected && control.IsVisible, "The regression control must reproduce WPF's inline-close failure.");
        control.Closing -= oldHandler; control.Close();

        foreach (bool synchronous in new[] { true, false })
        {
            var window = MakeWindow();
            var closer = new DeferredWindowClose(window);
            var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            bool allowed = false, insideClosing = false;
            int requests = 0, preparations = 0, closes = 0;
            window.Closing += async (_, e) =>
            {
                closes++;
                if (allowed) return;
                e.Cancel = true;
                if (requests++ != 0) return;
                insideClosing = true;
                try
                {
                    await (synchronous ? Task.CompletedTask : Task.Delay(20));
                    Check(closer.TryQueue(() =>
                    {
                        Check(!insideClosing, "Final Close must not run inside the original Closing callback.");
                        preparations++; allowed = true;
                    }), "A completed shutdown must queue its final close.");
                    Check(!closer.TryQueue(() => preparations += 100), "Repeated exit requests must not queue extra closes.");
                }
                finally { insideClosing = false; }
            };
            window.Closed += (_, _) => finished.TrySetResult();
            window.Show(); window.Close();
            if (!synchronous) window.Close(); // Another tray exit while shutdown is pending.
            await finished.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Check(preparations == 1 && !window.IsVisible, "Shutdown must finish exactly once without a visible window.");
            Check(closes == (synchronous ? 2 : 3), "The final close must take a separate native Closing pass.");
            Check(!closer.TryQueue(() => preparations++), "An already closed window must reject queued work.");
        }

        var abandoned = MakeWindow();
        var abandonedCloser = new DeferredWindowClose(abandoned);
        int latePreparation = 0;
        abandoned.Show();
        Check(abandonedCloser.TryQueue(() => latePreparation++), "A final close may be scheduled before another close wins.");
        abandoned.Close();
        await abandoned.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        Check(latePreparation == 0, "A queued close must not run after the window has already closed.");
        return checks;
    }
}
