using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace UeDtLauncher.Distribution;

internal static class EnrollmentProfileExport
{
    private const string PublicKeyFile = "release-public.pem";
    internal const string Help = "enrollment-profile --project-id <ID> --output <새 company-enrollment.json> [--role general|developer] [--environment prod|dev] [--channel stable|beta|dev] --config server.json";

    internal static async Task RunAsync(DistributionSettings settings, string configPath, string[] args, TextWriter output)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i++)
        {
            var flag = args[i];
            if (flag is "--error-details") continue;
            if (flag is not ("--project-id" or "--output" or "--role" or "--environment" or "--channel") ||
                i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal) ||
                !options.TryAdd(flag, args[++i]))
                throw new EnrollmentInputException([Help]);
        }
        if (!options.TryGetValue("--project-id", out var project) || !options.TryGetValue("--output", out var path))
            throw new EnrollmentInputException([Help]);
        await SaveAsync(settings, configPath, path, project, options.GetValueOrDefault("--role", "general"),
            options.GetValueOrDefault("--environment", "prod"), options.GetValueOrDefault("--channel", "stable"), output);
    }

    internal static async Task SaveAsync(DistributionSettings settings, string configPath, string path, string project,
        string role, string environment, string channel, TextWriter output, CancellationToken token = default)
    {
        ReleaseSidecar.Segment(project);
        DeviceCredentials.ValidateIdentifier(settings.SigningKeyId);
        if (string.IsNullOrWhiteSpace(path) || role is not ("general" or "developer") ||
            role == "general" && (environment != "prod" || channel != "stable") ||
            !KnownValues.Environments.Contains(environment, StringComparer.Ordinal) ||
            !KnownValues.Channels.Contains(channel, StringComparer.Ordinal))
            throw new EnrollmentInputException(["저장 경로와 에디션·트랙을 확인하세요. 일반은 prod/stable을 사용합니다."]);
        if (settings.AuthenticationMode != "request-signature-v1" ||
            !Uri.TryCreate(settings.PublicUrl, UriKind.Absolute, out var origin) || origin.Scheme is not ("http" or "https") ||
            origin.AbsolutePath != "/" || origin.UserInfo.Length != 0 || origin.Query.Length != 0 || origin.Fragment.Length != 0)
            throw new EnrollmentInputException(["서명 등록을 지원하는 서버의 공개 주소를 확인하세요."]);

        var signingPath = Path.GetFullPath(settings.SigningKeyPath);
        using var directory = EnrollmentDirectory.Open(Path.GetDirectoryName(signingPath)!);
        using var publicFile = OpenPublicKey(directory);
        if (OperatingSystem.IsWindows()) _ = MaintenanceStorage.RegularFileIdentity(publicFile);
        var length = publicFile.Length;
        if (length is <= 0 or > 4096)
            throw InvalidPublicKey();
        var bytes = new byte[(int)length];
        await publicFile.ReadExactlyAsync(bytes, token);
        if (publicFile.ReadByte() != -1) throw InvalidPublicKey();
        var pem = Encoding.UTF8.GetString(bytes).Trim();
        if (!PemEncoding.TryFind(pem, out var fields) || fields.Location.GetOffsetAndLength(pem.Length) != (0, pem.Length) ||
            !pem.AsSpan()[fields.Label].SequenceEqual("PUBLIC KEY"))
            throw InvalidPublicKey();
        using var key = ECDsa.Create();
        string sha;
        try
        {
            key.ImportFromPem(pem);
            if (key.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7") throw InvalidPublicKey();
            sha = Convert.ToHexString(SHA256.HashData(key.ExportSubjectPublicKeyInfo())).ToLowerInvariant();
        }
        catch (Exception error) when (error is CryptographicException or ArgumentException) { throw InvalidPublicKey(); }
        if (sha != ServerOverview.PublicFingerprint(signingPath, signer: true)) throw InvalidPublicKey();

        var profile = new
        {
            SchemaVersion = 1, ServerUrl = RequestSignatures.Origin(origin), ProjectId = project,
            Environment = environment, Channel = channel, Role = role, settings.SigningKeyId,
            PublicKeyPem = key.ExportSubjectPublicKeyInfoPem(), PublicKeySha256 = sha
        };
        await ServerOverview.SaveAsync(settings, configPath, path,
            JsonSerializer.Serialize(profile, JsonFiles.Options) + "\n", token);
        output.WriteLine("등록 프로필 저장 · " + HumanText.Safe(Path.GetFullPath(path)));
        output.WriteLine("서명 공개키 SHA-256 · " + sha);
    }

    private static FileStream OpenPublicKey(EnrollmentDirectory directory)
    {
        try { return directory.OpenFile(PublicKeyFile); }
        // Linux ENOENT and Windows ERROR_FILE_NOT_FOUND both use 2.
        catch (IOException error) when (error is FileNotFoundException ||
                                        error.InnerException is Win32Exception { NativeErrorCode: 2 })
        {
            var path = string.Concat(Path.Combine(directory.FullPath, PublicKeyFile)
                .Select(character => char.IsControl(character) ? ' ' : character));
            throw new EnrollmentInputException([
                $"등록용 서명 공개키 파일이 없습니다 · {path}",
                "현재 서버 서명 키에 대응하는 공개키를 승인본에서 복원한 뒤 등록 프로필을 다시 발급하세요."
            ]);
        }
    }

    private static EnrollmentInputException InvalidPublicKey() =>
        new(["현재 서명 키와 release-public.pem의 P-256 공개키를 확인하세요."]);
}
