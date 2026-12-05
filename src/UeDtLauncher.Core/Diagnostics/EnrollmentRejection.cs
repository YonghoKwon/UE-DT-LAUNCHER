using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace UeDtLauncher;

public static class EnrollmentRejection
{
    public const string ExistingName = "이 PC 이름은 이미 사용 중입니다. 새 이름으로 등록을 다시 요청하세요.";
    public const string RevokedName = "폐기된 PC 이름입니다. 새 이름으로 등록을 다시 요청하세요.";
    public const string ExistingKey = "이미 쓰는 키입니다. 새 이름으로 등록을 다시 요청하세요.";
    public const string DifferentRegistration = "등록 정보가 다릅니다. 새 이름으로 등록을 다시 요청하세요.";
    public const string ReceiptPrefix = "UE-DT-ENROLLMENT-REJECTED ";

    public static string RequestDigest(ReadOnlySpan<byte> request) => Convert.ToHexString(SHA256.HashData(request));

    internal static bool SameRequestDigest(string? left, string? right) =>
        left is { Length: 64 } && right is { Length: 64 } &&
        left.All(Uri.IsHexDigit) && string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    public static string SignedPayload(string json) => "ue-dt/enrollment-rejection/v1\n" + json;

    public static byte[] PublicKeyIdentity(string pem)
    {
        using var key = ECDsa.Create();
        key.ImportFromPem(pem);
        return SHA256.HashData(key.ExportSubjectPublicKeyInfo());
    }

    internal static string? NameConflictReason(string? message) => message?.Trim() switch
    {
        ExistingName => ExistingName,
        RevokedName => RevokedName,
        ExistingKey => ExistingKey,
        DifferentRegistration => DifferentRegistration,
        _ => null
    };

    public static string EncodeReceipt(EnrollmentRejectionResult result, Func<string, string> sign)
    {
        var json = JsonSerializer.Serialize(result, JsonFiles.Options);
        return ReceiptPrefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(json)) + "." +
            Convert.ToBase64String(Encoding.UTF8.GetBytes(sign(SignedPayload(json))));
    }

    internal static EnrollmentRejectionResult VerifyReceipt(string receipt, string origin, string requestSha256,
        string signingKeyId, string publicKeyPem, DateTimeOffset now)
    {
        receipt = receipt.Trim();
        if (receipt.Length > 4096 || !receipt.StartsWith(ReceiptPrefix, StringComparison.Ordinal) ||
            receipt[ReceiptPrefix.Length..].Split('.') is not [var body, var signature])
            throw new InvalidDataException("Invalid enrollment rejection receipt.");
        var payload = Encoding.UTF8.GetString(Convert.FromBase64String(body));
        var envelope = JsonSerializer.Deserialize<DetachedSignatureEnvelope>(
            Convert.FromBase64String(signature), JsonFiles.Options);
        if (envelope?.KeyId != signingKeyId || string.IsNullOrEmpty(envelope.Signature))
            throw new InvalidDataException("The enrollment receipt has no signature from the expected key.");
        ManifestSignatureVerifier.Verify(SignedPayload(payload), envelope.Signature, publicKeyPem);
        var result = JsonSerializer.Deserialize<EnrollmentRejectionResult>(payload, JsonFiles.Options);
        if (result is null || result.Origin != origin || !SameRequestDigest(result.RequestSha256, requestSha256) ||
            NameConflictReason(result.Reason) is null || result.ExpiresUtc <= now || result.ExpiresUtc > now.AddMinutes(15))
            throw new InvalidDataException("The enrollment rejection does not match the current request.");
        return result;
    }
}

public sealed record EnrollmentRejectionResult(string Origin, string RequestSha256, string Reason, bool CanReset,
    DateTimeOffset ExpiresUtc);
