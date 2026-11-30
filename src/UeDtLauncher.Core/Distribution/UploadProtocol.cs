using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace UeDtLauncher;

public sealed record UploadRoute(string Id, string Operation, int Index);
public sealed record UploadStatusReceipt(string Id, string State, IReadOnlyList<UploadChunkRange> Received, string? JobId, string SidecarDigest,
    string? IntakeState = null);
public sealed record UploadChunkRange(int Start, int End);
public sealed record SignedUploadStatus(string Payload, string Signature);

public static class UploadProtocol
{
    public const string Prefix = "/releases/_uploads/";
    public const int ChunkBytes = 768 * 1024;
    public const int MaxSidecarBytes = 1024 * 1024;
    public const int MaxChunks = 131072;
    public const long MaxPackageBytes = (long)ChunkBytes * MaxChunks;

    public static UploadRoute? Parse(string method, string raw)
    {
        if (!raw.StartsWith(Prefix, StringComparison.Ordinal) || raw.Length > 100) return null;
        var parts = raw[Prefix.Length..].Split('/');
        if (parts.Length is not (2 or 3) || !Guid.TryParseExact(parts[0], "N", out var id) ||
            id == Guid.Empty || parts[0] != id.ToString("N")) return null;
        if (parts.Length == 2 && (method, parts[1]) is ("PUT", "start") or ("PUT", "complete") or ("GET", "status"))
            return new(parts[0], parts[1], -1);
        if (parts.Length == 3 && method == "PUT" && parts[1] == "chunks" &&
            int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var index) &&
            index is >= 0 and < MaxChunks && parts[2] == index.ToString(CultureInfo.InvariantCulture))
            return new(parts[0], "chunks", index);
        return null;
    }

    public static string Digest(ReadOnlySpan<byte> data) => "sha-256=:" + Convert.ToBase64String(SHA256.HashData(data)) + ":";

    public static void ValidateDigest(string value)
    {
        if (value.Length != 54 || !value.StartsWith("sha-256=:", StringComparison.Ordinal) || !value.EndsWith(':'))
            throw new InvalidDataException("Invalid upload digest.");
        var decoded = Convert.FromBase64String(value[9..^1]);
        if (decoded.Length != 32 || Convert.ToBase64String(decoded) != value[9..^1])
            throw new InvalidDataException("Invalid upload digest.");
    }

    public static string Binding(RequestSignatureContext proof, string payload) =>
        JsonSerializer.Serialize(new[] { "ue-dt-upload-response-v1", proof.KeyId, proof.Nonce, proof.Method, proof.TargetUri, Digest(Encoding.UTF8.GetBytes(payload)) });
}

public static partial class RequestSignatures
{
    private const string UploadComponents = "\"@method\" \"@target-uri\" \"x-ue-dt-challenge\"";
    private const string UploadBodyComponents = " \"content-length\" \"content-digest\"";
    private static readonly Regex UploadParameters = new(
        "\\A;keyid=\"(?<key>[A-Za-z0-9][A-Za-z0-9._-]{0,63})\";nonce=\"(?<nonce>[A-Za-z0-9_-]{43})\";alg=\"ecdsa-p256-sha256\";tag=\"ue-dt-upload-v1\"\\z",
        RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private static string UploadInput(RequestSignatureContext proof) =>
        $"sig1=({UploadComponents}{(proof.Method == "PUT" ? UploadBodyComponents : "")});keyid=\"{proof.KeyId}\";nonce=\"{proof.Nonce}\";alg=\"{Algorithm}\";tag=\"ue-dt-upload-v1\"";

    public static RequestSignatureContext ParseUpload(string input, string method, string target)
    {
        var prefix = $"sig1=({UploadComponents}{(method == "PUT" ? UploadBodyComponents : "")})";
        if (input.Length > 1024 || !input.StartsWith(prefix, StringComparison.Ordinal))
            throw new InvalidDataException("Unsupported upload signature profile.");
        var match = UploadParameters.Match(input[prefix.Length..]);
        if (!match.Success) throw new InvalidDataException("Invalid upload signature parameters.");
        return new(match.Groups["key"].Value, match.Groups["nonce"].Value, method, target);
    }

    private static byte[] UploadBase(RequestSignatureContext proof, string challenge, long? length, string? digest)
    {
        if (!Uri.TryCreate(proof.TargetUri, UriKind.Absolute, out var uri) || UploadProtocol.Parse(proof.Method, uri.PathAndQuery) is null ||
            Target(uri) != proof.TargetUri || (proof.Method == "PUT" ? length is null or < 0 || digest is null : length is not null || digest is not null))
            throw new InvalidDataException("Unsupported signed upload.");
        // Reuse the normal target, identity, nonce and challenge validation.
        _ = SignatureBase(proof with { Method = "GET" }, challenge, null);
        if (digest is not null) UploadProtocol.ValidateDigest(digest);
        var fields = digest is null ? "" : $"\"content-length\": {length!.Value.ToString(CultureInfo.InvariantCulture)}\n\"content-digest\": {digest}\n";
        return Encoding.UTF8.GetBytes($"\"@method\": {proof.Method}\n\"@target-uri\": {proof.TargetUri}\n\"x-ue-dt-challenge\": {challenge}\n{fields}\"@signature-params\": {UploadInput(proof)[5..]}");
    }

    public static (string Input, string Signature) SignUpload(RequestSignatureContext proof, string challenge, long? length, string? digest, string privatePem)
    {
        using var key = ECDsa.Create();
        key.ImportFromPem(privatePem);
        DeviceCredentials.ValidateCurve(key);
        var signature = key.SignData(UploadBase(proof, challenge, length, digest), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return (UploadInput(proof), "sig1=:" + Convert.ToBase64String(signature) + ":");
    }

    public static bool VerifyUpload(RequestSignatureContext proof, string challenge, long? length, string? digest,
        string signatureHeader, string publicPem)
    {
        if (signatureHeader.Length != 95 || !signatureHeader.StartsWith("sig1=:", StringComparison.Ordinal) || !signatureHeader.EndsWith(':')) return false;
        var signature = Convert.FromBase64String(signatureHeader[6..^1]);
        if (signature.Length != 64) return false;
        using var key = ECDsa.Create();
        key.ImportFromPem(publicPem);
        DeviceCredentials.ValidateCurve(key);
        return key.VerifyData(UploadBase(proof, challenge, length, digest), signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    }
}
