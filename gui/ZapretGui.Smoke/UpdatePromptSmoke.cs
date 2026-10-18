using ZapretGui.Core;

namespace ZapretGui.Smoke;

internal static class UpdatePromptSmoke
{
    public static async Task<int> RunAsync()
    {
        int checks = 0;
        void Check(bool condition, string message)
        {
            checks++;
            if (!condition) throw new InvalidOperationException(message);
        }
        var release = new ForkRelease("test", "1.18.0", "1.10.3", "https://example.invalid/", "test.zip", "https://example.invalid/test.zip", 1, new string('a', 64), "https://example.invalid/checksum");
        var prepared = new UpdatePreparation(true, "Verified", release, "C:\\isolated-test\\update-plan.json", new string('a', 64));
        var progress = new Progress<double>();
        Check(UpdatePromptSession.IsValidatedPreparation(prepared), "Valid preparation must pass.");
        Check(!UpdatePromptSession.IsValidatedPreparation(prepared with { PlanPath = null }), "Missing helper plan must fail closed.");
        Check(!UpdatePromptSession.IsValidatedPreparation(prepared with { PlanSha256 = new string('g', 64) }), "Non-hex plan digest must fail closed.");
        Check(!UpdatePromptSession.IsValidatedPreparation(prepared with { Release = null }), "Missing release must fail closed.");
        Check(!UpdatePromptSession.IsValidatedPreparation(prepared with { Success = false }), "Failure must never become accepted.");
        Check(UpdatePromptSession.DownloadProgress(double.NaN) == 0 && UpdatePromptSession.DownloadProgress(double.PositiveInfinity) == 0, "Malformed progress must not escape to WPF.");
        Check(UpdatePromptSession.DownloadProgress(-1) == 0 && UpdatePromptSession.DownloadProgress(2) == 1, "Progress must be bounded.");
        Check(UpdatePromptSession.DisplayText("\u0000\u001b\r\n", "fallback") == "fallback", "Control-only messages must be replaced.");
        Check(UpdatePromptSession.DisplayText(new string('x', 500), "fallback").Length == 481, "Failure text must have a bounded display length.");

        int starts = 0;
        var begin = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource<UpdatePreparation>(TaskCreationOptions.RunContinuationsAsynchronously);
        using (var session = new UpdatePromptSession(async (_, _) =>
               {
                   Interlocked.Increment(ref starts);
                   begin.TrySetResult();
                   return await finish.Task;
               }))
        {
            Check(starts == 0 && !session.IsBusy && session.Settled.IsCompleted, "Opening a prompt must not prepare an update.");
            var first = session.StartAsync(progress);
            var duplicate = session.StartAsync(progress);
            await begin.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Check(ReferenceEquals(first, duplicate) && starts == 1, "Repeated clicks must share one operation.");
            finish.TrySetResult(prepared);
            Check((await first).Success && !session.IsBusy, "Consent must return the verified result.");
        }

        int discarded = 0;
        begin = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        finish = new TaskCompletionSource<UpdatePreparation>(TaskCreationOptions.RunContinuationsAsynchronously);
        using (var session = new UpdatePromptSession(async (_, _) =>
               {
                   begin.TrySetResult();
                   return await finish.Task; // Deliberately ignores cancellation.
               }, _ => discarded++))
        {
            var operation = session.StartAsync(progress);
            await begin.Task.WaitAsync(TimeSpan.FromSeconds(3));
            session.Cancel();
            finish.TrySetResult(prepared);
            var result = await operation;
            Check(!result.Success && session.CancellationRequested, "Cancellation must beat a late successful preparation.");
            Check(discarded == 1, "Cancelled prepared files must be handed to cleanup exactly once.");
        }

        starts = 0;
        using (var session = new UpdatePromptSession((_, _) =>
               {
                   starts++;
                   return starts == 1 ? Task.FromException<UpdatePreparation>(new Exception("secret-token")) : Task.FromResult(prepared);
               }))
        {
            var failed = await session.StartAsync(progress);
            Check(!failed.Success && !failed.Message.Contains("secret-token"), "Unexpected exceptions must not expose secrets in the popup.");
            Check((await session.StartAsync(progress)).Success && starts == 2, "Failed preparation must support a real retry.");
        }

        discarded = 0;
        using (var session = new UpdatePromptSession((_, _) => Task.FromResult(prepared with { PlanSha256 = "bad" }), _ => discarded++))
        {
            Check(!(await session.StartAsync(progress)).Success && discarded == 1, "Invalid successful preparations must be rejected and discarded.");
        }

        begin = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        finish = new TaskCompletionSource<UpdatePreparation>(TaskCreationOptions.RunContinuationsAsynchronously);
        discarded = 0;
        var disposedSession = new UpdatePromptSession(async (_, _) =>
        {
            begin.TrySetResult();
            return await finish.Task;
        }, _ => discarded++);
        var disposedOperation = disposedSession.StartAsync(progress);
        await begin.Task.WaitAsync(TimeSpan.FromSeconds(3));
        disposedSession.Dispose();
        finish.TrySetResult(prepared);
        Check(!(await disposedOperation).Success && discarded == 1, "Owner shutdown must never accept a late update.");
        bool disposedRejected = false;
        try { _ = disposedSession.StartAsync(progress); }
        catch (ObjectDisposedException) { disposedRejected = true; }
        Check(disposedRejected, "Closed prompts must reject a new download.");
        return checks;
    }
}
