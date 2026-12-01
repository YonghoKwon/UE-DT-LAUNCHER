using UeDtLauncher.Distribution.Authority;
using System.Net;
using System.Security.Cryptography;
using UeDtLauncher.Distribution;
using Xunit;

namespace UeDtLauncher.Tests;

public sealed class CredentialLifecycleTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("lifecycle-").FullName;
    private readonly IntakeStore store;
    private sealed class Clock : TimeProvider { public DateTimeOffset Now = DateTimeOffset.Parse("2030-01-01T00:00:00Z"); public override DateTimeOffset GetUtcNow() => Now; }
    public CredentialLifecycleTests() => store = new(new() { Root = root });
    public void Dispose() { Directory.Delete(root, true); }
    [Fact]
    public void ExpiryIsInclusiveDurableAndNeverRevivesAfterClockRollback()
    {
        var clock = new Clock(); var tokens = new DistributionTokens(store, clock);
        var token = tokens.Issue("pc", clock.Now.AddSeconds(1));
        Assert.Equal("pc", tokens.Authenticate(token)); clock.Now = clock.Now.AddSeconds(1);
        Assert.Null(tokens.Authenticate(token)); clock.Now = clock.Now.AddDays(-1);
        Assert.Null(new DistributionTokens(new(store.Settings), clock).Authenticate(token));
        Assert.True(tokens.List().Single().Expired);
    }
    [Fact]
    public void IndividualRevocationAndLegacyUnlimitedArePreserved()
    {
        var tokens = new DistributionTokens(store); var first = tokens.Issue("pc"); var second = tokens.Issue("pc");
        var id = tokens.List().First().Id; tokens.RevokeId(id);
        Assert.Null(tokens.Authenticate(first)); Assert.Equal("pc", tokens.Authenticate(second));
        Assert.All(tokens.List(), m => Assert.Null(m.ExpiresAtUtc));
        Assert.DoesNotContain(first, System.Text.Json.JsonSerializer.Serialize(tokens.List()));
    }
    [Fact]
    public void AuditFailureRollsBackIssueAndRevoke()
    {
        var tokens = new DistributionTokens(store); var token = tokens.Issue("pc"); var id = tokens.List().Single().Id;
        AuthorityDisk.Boundary.Value = FileAuthorityFixtures.FailBeforeHead;
        try
        {
            Assert.Throws<IOException>(() => tokens.RevokeId(id)); Assert.Equal("pc", tokens.Authenticate(token));
            Assert.Throws<IOException>(() => tokens.Issue("pc")); Assert.Single(tokens.List());
        }
        finally { AuthorityDisk.Boundary.Value = null; }
    }
    [Fact]
    public void DeviceExpiryIsLatchedAndKeyIdCanNeverBeReused()
    {
        var clock = new Clock(); var keys = new DistributionDeviceKeys(store, clock);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var registration = new DevicePublicKey(1, "pc-key", key.ExportSubjectPublicKeyInfoPem());
        keys.Add("pc", registration, clock.Now); Assert.True(keys.Find("pc-key")!.Expired);
        clock.Now = clock.Now.AddDays(-1); Assert.True(keys.Find("pc-key")!.Revoked);
        Assert.Throws<InvalidDataException>(() => keys.Add("another", registration));
    }
    [Fact]
    public void ExpiryAuditFailureNeverPartiallyCommitsAndConcurrentLatchIsOnce()
    {
        var clock=new Clock();var tokens=new DistributionTokens(store,clock);var token=tokens.Issue("pc",clock.Now);
        AuthorityDisk.Boundary.Value = FileAuthorityFixtures.FailBeforeHead;
        try { Assert.Throws<IOException>(() => tokens.Authenticate(token)); }
        finally { AuthorityDisk.Boundary.Value = null; }
        Assert.False(tokens.List().Single().Expired);
        Parallel.For(0,10,_=>Assert.Null(tokens.Authenticate(token)));
        Assert.Single(FileAuthorityFixtures.Audit(store, "credential-expired"));
    }
    [Fact]
    public void CanonicalAddressRejectsDuplicateMalformedProxyValuesAndNeverTrustsRemoteHeaders()
    {
        Assert.Null(DistributionClientAddress.Resolve(IPAddress.Loopback, ["203.0.113.4", "203.0.113.5"]));
        Assert.Null(DistributionClientAddress.Resolve(IPAddress.Loopback, ["bad"]));
        Assert.Equal(IPAddress.Parse("192.0.2.1"), DistributionClientAddress.Resolve(IPAddress.Parse("192.0.2.1"), ["203.0.113.4"]));
        Assert.Equal(IPAddress.Parse("192.0.2.1"), DistributionClientAddress.Resolve(IPAddress.Parse("::ffff:192.0.2.1"), ["203.0.113.4"]));
        Assert.Equal(IPAddress.Parse("203.0.113.4"), DistributionClientAddress.Resolve(IPAddress.Parse("::ffff:127.0.0.1"), ["203.0.113.4"]));
    }
    [Fact]
    public void RequestLimitsAreDisabledByDefaultAndNeverQueueExcessDownloads()
    {
        var unlimited = new DistributionRequestLimits(new()); Assert.True(unlimited.AllowRequest());
        var limited = new DistributionRequestLimits(new() { MaxApiRequestsPerSecond = 1, MaxConcurrentDownloads = 1 });
        Assert.True(limited.AllowRequest()); Assert.False(limited.AllowRequest());
        using (var first = limited.Download()) { Assert.NotNull(first); Assert.Null(limited.Download()); }
        using var next = limited.Download(); Assert.NotNull(next);
        Assert.Throws<InvalidDataException>(() => new DistributionRequestLimits(new() { MaxConcurrentDownloads = 0 }));
    }
}
