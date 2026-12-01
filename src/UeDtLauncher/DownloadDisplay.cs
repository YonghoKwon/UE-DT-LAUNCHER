namespace UeDtLauncher;

internal sealed class DownloadTransferRate
{
    private long? _lastBytes;
    private long _lastSample;
    private long _started;
    internal double BytesPerSecond { get; private set; }
    internal long SampleMilliseconds => _lastSample - _started;

    internal void Reset()
    {
        _lastBytes = null;
        _lastSample = _started = 0;
        BytesPerSecond = 0;
    }

    internal void Sample(long? networkBytes, long now)
    {
        if (networkBytes is null or < 0) { Reset(); return; }
        if (_lastBytes is null || networkBytes < _lastBytes)
        {
            _started = _lastSample = now;
            _lastBytes = networkBytes;
            BytesPerSecond = 0;
            return;
        }

        var elapsed = now - _lastSample;
        if (elapsed < 400) return;
        var instantaneous = (networkBytes.Value - _lastBytes.Value) * 1000.0 / elapsed;
        if (instantaneous == 0) _started = now;
        BytesPerSecond = instantaneous == 0 || BytesPerSecond == 0
            ? instantaneous : BytesPerSecond * 0.6 + instantaneous * 0.4;
        _lastBytes = networkBytes;
        _lastSample = now;
    }
}

internal static class DownloadDisplay
{
    private static readonly string[] Units = ["B", "KiB", "MiB", "GiB", "TiB", "PiB", "EiB"];

    internal static bool TryGetCounts(LauncherProgress progress, out long received, out long total)
    {
        total = progress.TotalBytes ?? 0;
        received = progress.CurrentBytesDownloaded ?? progress.BytesDownloaded ?? -1;
        if (received < 0 || total <= 0) return false;
        received = Math.Min(received, total);
        return true;
    }

    internal static int Percent(long received, long total) => received >= total ? 100 :
        Math.Clamp((int)(received / (double)total * 100), 0, 99);

    internal static string Bytes(long bytes)
    {
        var value = (double)Math.Max(0, bytes);
        var unit = 0;
        while (value >= 1024 && unit < Units.Length - 1) { value /= 1024; unit++; }
        return $"{value.ToString(unit >= 3 ? "0.0" : "0.#")} {Units[unit]}";
    }

    internal static string Speed(double speed) => speed > 0 ? $"{Bytes((long)speed)}/s" : "속도 측정 중";

    internal static string Remaining(long? received, long? total, double speed, long sampleMilliseconds)
    {
        if (sampleMilliseconds < 10_000 || speed <= 0 || total is null or <= 0 || received is null)
            return "계산 중";
        var seconds = Math.Ceiling(Math.Max(0, total.Value - received.Value) / speed);
        return seconds < 60 ? $"약 {seconds:0}초" : $"약 {Math.Ceiling(seconds / 60):0}분";
    }
}
