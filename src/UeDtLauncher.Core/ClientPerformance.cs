using System.Diagnostics;

namespace UeDtLauncher;

/// <summary>
/// Per-update counters. Hash/copy are summed active worker times. Download is staging wall time
/// including copy, hash verification and retries; apply is commit wall time. These durations overlap.
/// </summary>
public sealed record LauncherPerformanceMetrics(
    double HashMilliseconds, double DownloadMilliseconds, double CopyMilliseconds,
    double ApplyMilliseconds, long NetworkBytes, long ReusedBytes);

internal sealed class ClientPerformanceCounters
{
    private long _hashTicks, _downloadTicks, _copyTicks, _applyTicks, _networkBytes, _reusedBytes;
    internal void AddHash(long started) => Interlocked.Add(ref _hashTicks, Stopwatch.GetTimestamp() - started);
    internal void AddDownload(long started) => Interlocked.Add(ref _downloadTicks, Stopwatch.GetTimestamp() - started);
    internal void AddCopy(long started) => Interlocked.Add(ref _copyTicks, Stopwatch.GetTimestamp() - started);
    internal void AddApply(long started) => Interlocked.Add(ref _applyTicks, Stopwatch.GetTimestamp() - started);
    internal void AddNetworkBytes(long bytes) => Interlocked.Add(ref _networkBytes, bytes);
    internal void AddReusedBytes(long bytes) => Interlocked.Add(ref _reusedBytes, bytes);
    internal LauncherPerformanceMetrics Snapshot() => new(
        Milliseconds(ref _hashTicks), Milliseconds(ref _downloadTicks), Milliseconds(ref _copyTicks),
        Milliseconds(ref _applyTicks), Interlocked.Read(ref _networkBytes), Interlocked.Read(ref _reusedBytes));
    private static double Milliseconds(ref long ticks) => Interlocked.Read(ref ticks) * 1000.0 / Stopwatch.Frequency;
}

internal static class BoundedFileWorkers
{
    // Parallel.ForEachAsync cancels siblings on failure and joins every worker before throwing.
    internal static Task RunAsync(int count, int concurrency, Func<int, CancellationToken, ValueTask> work,
        CancellationToken cancellationToken) => Parallel.ForEachAsync(Enumerable.Range(0, count),
        new ParallelOptions { MaxDegreeOfParallelism = concurrency, CancellationToken = cancellationToken }, work);
}

internal sealed class DownloadProgressAggregator
{
    private readonly object _gate = new();
    private readonly long[] _highWater;
    private readonly long[] _received;
    private readonly bool[] _completed;
    private readonly bool[] _retainedPartial;
    private readonly IReadOnlyList<ManifestFile> _files;
    private readonly Action<LauncherProgress> _report;
    private readonly long _total;
    private readonly Func<long> _timestamp;
    private long _logicalBytes, _receivedBytes, _lastReport;
    private int _completedCount;
    private int _retainedPartialCount;

    internal DownloadProgressAggregator(IReadOnlyList<ManifestFile> files, Action<LauncherProgress> report, Func<long>? timestamp = null)
    {
        _files = files; _report = report;
        _timestamp = timestamp ?? Stopwatch.GetTimestamp; _lastReport = _timestamp();
        _highWater = new long[files.Count]; _completed = new bool[files.Count];
        _received = new long[files.Count];
        _retainedPartial = new bool[files.Count];
        _total = files.Sum(file => Math.Max(0, file.Size));
    }

    internal void Report(int index, long bytes, bool completed = false, bool retainedPartial = false)
    {
        lock (_gate)
        {
            var value = Math.Clamp(bytes, 0, Math.Max(0, _files[index].Size));
            var before = _receivedBytes;
            _receivedBytes += value - _received[index];
            _received[index] = value;
            // A retried request or a restarted Range transfer never counts logical bytes twice.
            if (value > _highWater[index]) { _logicalBytes += value - _highWater[index]; _highWater[index] = value; }
            if (completed && !_completed[index]) { _completed[index] = true; _completedCount++; }
            if (_retainedPartial[index] != retainedPartial)
            {
                _retainedPartial[index] = retainedPartial;
                _retainedPartialCount += retainedPartial ? 1 : -1;
            }
            var available = _retainedPartialCount > 0;
            var now = _timestamp();
            // Small files may enter and leave the pauseable state on consecutive reads.
            // Publish that signal with the same throttle as the rest of download progress.
            // Publish entry to verification and the return to downloading on a retry immediately.
            var verificationChanged = (before == _total) != (_receivedBytes == _total);
            if (!verificationChanged && _completedCount != _files.Count && Stopwatch.GetElapsedTime(_lastReport, now).TotalMilliseconds < 200) return;
            _lastReport = now;
            var percent = _total <= 0 ? 65 : 35 + Math.Clamp(_logicalBytes / (double)_total, 0, 1) * 30;
            _report(new LauncherProgress("DownloadProgress", _files[index].Path, percent,
                _logicalBytes, _total, _completedCount, _files.Count, PauseAvailable: available,
                CurrentBytesDownloaded: _receivedBytes == _logicalBytes ? null : _receivedBytes));
        }
    }
}
