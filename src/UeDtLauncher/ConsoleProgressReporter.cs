using System.Globalization;

namespace UeDtLauncher;

/// <summary>Renders the portable CLI run as an in-place TTY line or plain redirected lines.</summary>
public sealed class ConsoleProgressReporter
{
    private readonly TextWriter _output;
    private readonly Func<int>? _columns;
    private readonly DownloadTransferRate _rate = new();
    private long _lastRedrawMs;
    private int _previousWidth;
    private bool _downloadReceived;
    private int? _reportedFileCount;

    public ConsoleProgressReporter() : this(Console.Out, Console.IsOutputRedirected ? null : () => Console.WindowWidth) { }

    internal ConsoleProgressReporter(TextWriter output, Func<int>? columns)
    {
        _output = output;
        _columns = columns;
    }

    public void Report(LauncherProgress progress)
    {
        if (progress.Stage == "DownloadProgress")
        {
            HandleDownloadProgress(progress);
            return;
        }

        Finish();
        if (progress.Stage is "Download" or "RateLimitWait" or "Retry")
        {
            _rate.Reset();
            if (progress.Stage == "Download") _reportedFileCount = null;
        }
        if (_columns is null)
        {
            _output.WriteLine(FormatPlainLine(progress));
            return;
        }

        _output.WriteLine(progress.Stage switch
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
        _output.WriteLine();
        _previousWidth = 0;
    }

    private void HandleDownloadProgress(LauncherProgress progress)
    {
        if (!DownloadDisplay.TryGetCounts(progress, out var received, out var total)) return;
        var now = Environment.TickCount64;
        _rate.Sample(progress.Performance?.NetworkBytes, now);
        var files = progress.FileIndex is { } fileIndex && progress.FileCount is { } fileCount
            ? $"파일 {fileIndex}/{fileCount}" : null;
        var completedFiles = progress.FileCount is not null && progress.FileIndex == progress.FileCount;
        if (_columns is null && (completedFiles || _reportedFileCount is null || now - _lastRedrawMs >= 1000))
        {
            _lastRedrawMs = now;
            _reportedFileCount = progress.FileIndex ?? 0;
            _output.WriteLine($"[DownloadProgress] {files} · {DownloadDisplay.Bytes(received)} / {DownloadDisplay.Bytes(total)}");
        }
        if (received >= total)
        {
            var firstFullByteCount = !_downloadReceived;
            if (!firstFullByteCount && !completedFiles) return;
            _downloadReceived = true;
            if (_columns is not null)
            {
                var finalColumns = _columns();
                WriteInPlace(FormatProgressLine(received, total, 0, 0, finalColumns, files), finalColumns);
                Finish();
                if (progress.FileIndex < progress.FileCount)
                    _output.WriteLine("[Verify] 다운로드한 파일 검증 중");
            }
            else if (firstFullByteCount) _output.WriteLine($"[Download] 다운로드 100% · {DownloadDisplay.Bytes(total)}. 파일 검증 후 적용합니다.");
            return;
        }

        _downloadReceived = false;
        if (_columns is null || (_previousWidth > 0 && now - _lastRedrawMs < 100)) return;
        _lastRedrawMs = now;
        var columns = _columns();
        WriteInPlace(FormatProgressLine(received, total, _rate.BytesPerSecond, _rate.SampleMilliseconds, columns, files), columns);
    }

    private void WriteInPlace(string line, int columns)
    {
        var width = DisplayWidth(line);
        _output.Write('\r');
        _output.Write(line);
        var padding = Math.Min(_previousWidth, AvailableWidth(columns)) - width;
        if (padding > 0) _output.Write(new string(' ', padding));
        _previousWidth = width;
    }

    private static string FormatPlainLine(LauncherProgress progress) =>
        progress.Stage == "RateLimitWait" && progress.RetryAfterSeconds is { } seconds
            ? $"[RateLimitWait] 서버 대기 (429) · 약 {seconds}초 뒤 다시 확인합니다."
            : progress.Percent.HasValue
            ? $"[{progress.Stage}] {progress.Message} ({progress.Percent:0}%)"
            : $"[{progress.Stage}] {progress.Message}";

    internal static string FormatProgressLine(long received, long total, double speed, long sampleMilliseconds, int columns, string? files = null)
    {
        var percent = DownloadDisplay.Percent(received, total);
        var summary = $"다운로드 {percent.ToString(CultureInfo.InvariantCulture)}% · {DownloadDisplay.Bytes(Math.Min(received, total))} / {DownloadDisplay.Bytes(total)}";
        if (files is not null) summary += $" · {files}";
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
