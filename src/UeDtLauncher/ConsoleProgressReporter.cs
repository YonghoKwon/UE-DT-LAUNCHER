using System.Globalization;

namespace UeDtLauncher;

/// <summary>Renders the portable CLI run as an in-place TTY line or plain redirected lines.</summary>
public sealed class ConsoleProgressReporter
{
    private readonly bool _interactive = !Console.IsOutputRedirected;
    private readonly DownloadTransferRate _rate = new();
    private long _lastRedrawMs;
    private int _previousWidth;
    private bool _downloadReceived;

    public void Report(LauncherProgress progress)
    {
        if (progress.Stage == "DownloadProgress")
        {
            HandleDownloadProgress(progress);
            return;
        }

        Finish();
        if (progress.Stage is "Download" or "RateLimitWait") _rate.Reset();
        if (!_interactive)
        {
            Console.Out.WriteLine(FormatPlainLine(progress));
            return;
        }

        Console.Out.WriteLine(progress.Stage switch
        {
            "Download" => $"[Download] 다운로드 준비 중 · {progress.Message}",
            "Apply" => $"[Apply] 설치 적용 중 · {progress.Message}",
            _ => FormatPlainLine(progress)
        });
    }

    /// <summary>Closes an open in-place line, including on cancellation or failure.</summary>
    public void Finish()
    {
        if (_previousWidth == 0) return;
        Console.Out.WriteLine();
        _previousWidth = 0;
    }

    private void HandleDownloadProgress(LauncherProgress progress)
    {
        if (progress is not { BytesDownloaded: >= 0, TotalBytes: > 0 }) return;
        var received = progress.BytesDownloaded.Value;
        var total = progress.TotalBytes.Value;
        var now = Environment.TickCount64;
        _rate.Sample(progress.Performance?.NetworkBytes, now);
        if (received >= total)
        {
            if (_downloadReceived) return;
            _downloadReceived = true;
            if (_interactive)
            {
                WriteInPlace(FormatProgressLine(received, total, 0, 0, Console.WindowWidth));
                Finish();
                if (progress.FileIndex < progress.FileCount)
                    Console.Out.WriteLine("[Verify] 다운로드한 파일 검증 중");
            }
            else Console.Out.WriteLine($"[Download] 다운로드 100% · {DownloadDisplay.Bytes(total)}. 파일 검증 후 적용합니다.");
            return;
        }

        if (!_interactive || (_previousWidth > 0 && now - _lastRedrawMs < 100)) return;
        _lastRedrawMs = now;
        WriteInPlace(FormatProgressLine(received, total, _rate.BytesPerSecond, _rate.SampleMilliseconds, Console.WindowWidth));
    }

    private void WriteInPlace(string line)
    {
        var width = DisplayWidth(line);
        Console.Out.Write('\r');
        Console.Out.Write(line);
        var padding = Math.Min(_previousWidth, AvailableWidth(Console.WindowWidth)) - width;
        if (padding > 0) Console.Out.Write(new string(' ', padding));
        _previousWidth = width;
    }

    private static string FormatPlainLine(LauncherProgress progress) =>
        progress.Percent.HasValue
            ? $"[{progress.Stage}] {progress.Message} ({progress.Percent:0}%)"
            : $"[{progress.Stage}] {progress.Message}";

    internal static string FormatProgressLine(long received, long total, double speed, long sampleMilliseconds, int columns)
    {
        var percent = DownloadDisplay.Percent(received, total);
        var summary = $"다운로드 {percent.ToString(CultureInfo.InvariantCulture)}% · {DownloadDisplay.Bytes(Math.Min(received, total))} / {DownloadDisplay.Bytes(total)}";
        var width = AvailableWidth(columns);
        if (percent < 100)
        {
            var remaining = DownloadDisplay.Remaining(received, total, speed, sampleMilliseconds);
            var full = $"{summary} · {DownloadDisplay.Speed(speed)} · {remaining}{(remaining == "계산 중" ? "" : " 남음")}";
            if (DisplayWidth(full) <= width) return full;
            var compact = $"{summary} · {DownloadDisplay.Speed(speed)}";
            if (DisplayWidth(compact) <= width) return compact;
        }
        if (DisplayWidth(summary) <= width) return summary;
        return $"{percent.ToString(CultureInfo.InvariantCulture)}%";
    }

    private static int AvailableWidth(int columns) => columns > 0 ? columns - 1 : 79;

    // The progress line contains our Hangul labels and formatted numbers, never user file names.
    private static int DisplayWidth(string line) => line.Sum(character => character is >= '가' and <= '힣' ? 2 : 1);
}
