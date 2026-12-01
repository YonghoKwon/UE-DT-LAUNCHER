using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace UeDtLauncher.Distribution;

internal static class EnrollmentObservations
{
    internal static bool IsDigest(string? value) => value is { Length: 64 } &&
        value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    internal static async Task<EnrollmentObservation> IssueAsync(DistributionSettings settings, string digest, IPAddress address,
        DateTimeOffset now, CancellationToken token)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        var value = new EnrollmentObservation(address.ToString(), now.ToUnixTimeSeconds(), "");
        return value with { Proof = Convert.ToHexString(await ComputeAsync(settings, digest, value, token)).ToLowerInvariant() };
    }

    internal static async Task<string?> VerifyAsync(DistributionSettings settings, DeviceEnrollmentBundle bundle)
    {
        var value = bundle.Observation;
        if (value is null || !IsDigest(value.Proof) || !IPAddress.TryParse(value.Address, out var address) ||
            address.ToString() != value.Address || value.Address.Contains('%') || IPAddress.IsLoopback(address)) return null;
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (value.IssuedAtUnixSeconds < now - TimeSpan.FromDays(2).TotalSeconds || value.IssuedAtUnixSeconds > now + 60)
            return null;
        var expected = await ComputeAsync(settings, bundle.ObservationDigest(), value, CancellationToken.None);
        return CryptographicOperations.FixedTimeEquals(Convert.FromHexString(value.Proof), expected) ? value.Address : null;
    }

    private static async Task<byte[]> ComputeAsync(DistributionSettings settings, string digest, EnrollmentObservation value,
        CancellationToken token)
    {
        // Derive an independent MAC key. This endpoint does not use the release signing operation.
        token.ThrowIfCancellationRequested();
        var source = await EnrollmentInputs.ReadBoundedAsync(settings.SigningKeyPath, 16 * 1024);
        try
        {
            var key = HMACSHA256.HashData(source, "UE-DT-LAUNCHER enrollment observation key v1"u8);
            try
            {
                var origin = RequestSignatures.Origin(new Uri(settings.PublicUrl));
                var payload = FormattableString.Invariant($"{origin}\n{settings.SigningKeyId}\n{digest}\n{value.Address}\n{value.IssuedAtUnixSeconds}");
                return HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(payload));
            }
            finally { CryptographicOperations.ZeroMemory(key); }
        }
        finally { CryptographicOperations.ZeroMemory(source); }
    }
}
