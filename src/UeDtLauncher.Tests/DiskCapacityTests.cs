using UeDtLauncher.Distribution;
using Xunit;

namespace UeDtLauncher.Tests;

public sealed class DiskCapacityTests
{
    [Theory]
    [InlineData(799, "ok")]
    [InlineData(800, "warn")]
    [InlineData(801, "warn")]
    [InlineData(899, "warn")]
    [InlineData(900, "critical")]
    [InlineData(901, "critical")]
    public void UsedPercentageThresholdsAreInclusive(int used, string status)
        => Assert.Equal(status, DiskCapacity.Evaluate(1000, 1000 - used, 1000 - used, 0, new()).Status);

    [Theory]
    [InlineData(301, "ok")]
    [InlineData(300, "ok")]
    [InlineData(299, "warn")]
    [InlineData(151, "warn")]
    [InlineData(150, "warn")]
    [InlineData(149, "critical")]
    public void ZipHeadroomThresholdsAreStrict(int free, string status)
        => Assert.Equal(status, DiskCapacity.Evaluate(1000, 1000, free, 100, new()).Status);

    [Fact]
    public void CriticalWinsAndReasonsIdentifyBothThresholds()
    {
        var capacity = DiskCapacity.Evaluate(1000, 200, 149, 100, new());
        Assert.Equal("critical", capacity.Status);
        Assert.Equal(new[] { "used-percent-warning", "free-below-critical-zip-multiple" }, capacity.Reasons);
    }

    [Fact]
    public void UsesConfiguredThresholdsAndRejectsInvalidOrdering()
    {
        var settings = new DiskWarningSettings { WarnUsedPercent = 60, CriticalUsedPercent = 75, WarnFreeZipMultiplier = 2, CriticalFreeZipMultiplier = 1 };
        Assert.Equal("warn", DiskCapacity.Evaluate(1000, 400, 400, 0, settings).Status);
        Assert.Equal("critical", DiskCapacity.Evaluate(1000, 1000, 99, 100, settings).Status);
        settings.CriticalUsedPercent = 59;
        Assert.Throws<InvalidDataException>(() => DiskCapacity.Evaluate(1000, 400, 400, 0, settings));
    }
}
