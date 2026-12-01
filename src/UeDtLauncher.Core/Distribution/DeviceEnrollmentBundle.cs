using System.Text.Json.Serialization;
using System.Security.Cryptography;
using System.Text.Json;

namespace UeDtLauncher;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DeviceEnrollmentBundle(
    [property: JsonRequired] int SchemaVersion,
    [property: JsonRequired] string ClientId,
    [property: JsonRequired] string KeyId,
    [property: JsonRequired] string PublicKeyPem,
    [property: JsonRequired] string HostName,
    [property: JsonRequired] string[] Ipv4Addresses,
    [property: JsonRequired] DateTimeOffset CreatedAtUtc)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public EnrollmentObservation? Observation { get; init; }

    public string ObservationDigest() => Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(this with { Observation = null }, JsonFiles.Options))).ToLowerInvariant();
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EnrollmentObservation(
    [property: JsonRequired] string Address,
    [property: JsonRequired] long IssuedAtUnixSeconds,
    [property: JsonRequired] string Proof);
