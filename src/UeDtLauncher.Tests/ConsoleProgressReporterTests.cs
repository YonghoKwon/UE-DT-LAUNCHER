using Xunit;

namespace UeDtLauncher.Tests;

public class ConsoleProgressReporterTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(50, 50)]
    [InlineData(100, 100)]
    [InlineData(-10, 0)]
    [InlineData(150, 100)]
    public void ProgressLine_UsesAndClampsBytePercentage(long bytes, int expected)
    {
        Assert.StartsWith($"다운로드 {expected}%", ConsoleProgressReporter.FormatProgressLine(bytes, 100, 0, 0, 80));
    }

    [Theory]
    [InlineData(60)]
    [InlineData(80)]
    public void ProgressLine_FitsTerminalAndReportsBytesAndNetworkSpeed(int columns)
    {
        const long mib = 1024 * 1024;
        var line = ConsoleProgressReporter.FormatProgressLine(34 * mib, 74 * mib, 12 * mib, 10_000, columns);
        Assert.StartsWith("다운로드 45%", line);
        Assert.Contains("34 MiB / 74 MiB", line);
        Assert.Contains("12 MiB/s", line);
        Assert.InRange(line.Sum(c => c >= '가' && c <= '힣' ? 2 : 1), 1, columns - 1);
        if (columns == 80) Assert.Contains("약 4초 남음", line);
    }

    [Fact]
    public void Rate_UsesOnlyNetworkBytesAndRestartsAfterWaitOrMissingMetrics()
    {
        var rate = new DownloadTransferRate();
        rate.Sample(0, 0);
        rate.Sample(0, 12_000); // Local reuse may advance bytes without network I/O.
        Assert.Equal(0, rate.BytesPerSecond);
        rate.Sample(2000, 13_000);
        Assert.Equal(2000, rate.BytesPerSecond);
        Assert.Equal(1000, rate.SampleMilliseconds);
        rate.Reset();
        rate.Sample(4000, 60_000);
        Assert.Equal(0, rate.BytesPerSecond);
        rate.Sample(7000, 61_000);
        Assert.Equal(3000, rate.BytesPerSecond);
        rate.Sample(null, 62_000);
        Assert.Equal(0, rate.BytesPerSecond);
    }

    [Fact]
    public void ProgressLine_DistinguishesUnknownEtaAndCompletedDownload()
    {
        const long mib = 1024 * 1024;
        var active = ConsoleProgressReporter.FormatProgressLine(999 * mib, 1000 * mib, 0, 0, 80);
        Assert.StartsWith("다운로드 99%", active);
        Assert.Contains("계산 중", active);
        var finished = ConsoleProgressReporter.FormatProgressLine(1000 * mib, 1000 * mib, 0, 0, 80);
        Assert.StartsWith("다운로드 100%", finished);
        Assert.DoesNotContain("계산 중", finished);
    }

    [Fact]
    public void ReporterShowsRetransferAfterVerificationFailed()
    {
        using var output = new StringWriter();
        var reporter = new ConsoleProgressReporter(output, () => 80);
        var downloaded = new LauncherProgress("DownloadProgress", "payload", BytesDownloaded: 100, TotalBytes: 100,
            FileIndex: 0, FileCount: 1);
        reporter.Report(downloaded);
        reporter.Report(new("Retry", "hash mismatch"));
        reporter.Report(downloaded with { CurrentBytesDownloaded = 42 });
        reporter.Report(downloaded);
        reporter.Finish();

        var drawing = output.ToString();
        var firstCheck = drawing.IndexOf("[Verify]", StringComparison.Ordinal);
        var retry = drawing.IndexOf("다운로드 42% · 42 B / 100 B", StringComparison.Ordinal);
        var secondCheck = drawing.LastIndexOf("[Verify]", StringComparison.Ordinal);
        Assert.True(firstCheck >= 0 && firstCheck < retry && retry < secondCheck, drawing);
    }
}
