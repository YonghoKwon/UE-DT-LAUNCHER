using System.Diagnostics;

namespace UeDtLauncher.Distribution;

internal sealed record IntakeScanDiagnostic(IntakeScanOperation Operation, string SupportId)
{
    internal const string ErrorType = "IntakeStorageIo";
}

internal static class UploadStatusScanner
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan DiagnosticInterval = TimeSpan.FromMinutes(1);

    internal static async Task RunAsync(IntakeStore store, Action<Exception> logFailure,
        Action<IntakeScanDiagnostic> logIntakeFailure, CancellationToken token)
    {
        var projection = new UploadStatusProjection(store, logFailure);
        var lastReport = new Dictionary<IntakeScanOperation, long>();
        try
        {
            await projection.RefreshAsync(token);
            while (!token.IsCancellationRequested)
            {
                try { await FtpIntake.RecoverAsync(store, logFailure, token); }
                catch (Exception error) when (IntakeStore.IsStorageAccessError(error))
                {
                    Report(IntakeScanOperation.FtpRecovery);
                }
                // A scan can do synchronous work before its first yield. Give the status
                // timer its own continuation so it can observe the live job during that work.
                var scan = Task.Run(ScanAsync, token);
                using (var timer = new PeriodicTimer(Interval))
                {
                    try
                    {
                        while (!scan.IsCompleted)
                        {
                            var tick = timer.WaitForNextTickAsync(token).AsTask();
                            if (await Task.WhenAny(scan, tick) == scan || !await tick) break;
                            await projection.RefreshAsync(token);
                        }
                    }
                    finally { await scan; }
                }
                await projection.RefreshAsync(token);
                await Task.Delay(Interval, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }

        async Task ScanAsync()
        {
            try { await store.ScanAsync(token, Report); }
            catch (Exception error) when (IntakeStore.IsStorageAccessError(error)) { Report(IntakeScanOperation.Discovery); }
        }

        void Report(IntakeScanOperation operation)
        {
            lock (lastReport)
            {
                var now = Stopwatch.GetTimestamp();
                if (lastReport.TryGetValue(operation, out var previous) &&
                    Stopwatch.GetElapsedTime(previous, now) < DiagnosticInterval) return;
                lastReport[operation] = now;
                logIntakeFailure(new(operation, Guid.NewGuid().ToString("N")));
            }
        }
    }
}
