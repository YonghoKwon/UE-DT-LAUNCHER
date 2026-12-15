using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;

namespace UeDtLauncher;

public static partial class Program
{
    private static async Task<int> RunEnrollmentAsync(string[] args)
    {
        if (args.FirstOrDefault() == "reset" || args.Contains("--profile", StringComparer.OrdinalIgnoreCase) ||
            args.Contains("--session", StringComparer.OrdinalIgnoreCase))
            return await RunEnrollmentWizardAsync(args);
        LauncherBuildInfo.RequireEnrollmentRole("general");
        var action = args.FirstOrDefault();
        var options = args.Skip(1).ToArray();
        var values = action switch
        {
            "prepare" => new[] { "--name", "--key-id", "--client", "--output", "--storage", "--address" },
            "finish" => new[] { "--server-url", "--project-id", "--platform", "--credential-name", "--signing-key-id", "--public-key", "--output", "--storage" },
            _ => throw new CliArgumentException("Use enroll prepare or enroll finish.")
        };
        for (var index = 0; index < options.Length; index++)
        {
            if (values.Contains(options[index], StringComparer.OrdinalIgnoreCase)) index++;
            else if (!options[index].Equals("--force", StringComparison.OrdinalIgnoreCase))
                throw new CliArgumentException("Unsupported enrollment option.");
        }

        var storage = Get(options, "--storage") ?? "managed";
        var layout = DeviceCredentials.StorageLayout(storage);
        return action == "prepare" ? await PrepareEnrollmentAsync(options, layout) : await FinishEnrollmentAsync(options, storage);
    }

    private static async Task<int> PrepareEnrollmentAsync(string[] args, ManagedLauncherPathLayout? layout)
    {
        var name = Required(args, "--name");
        var keyId = DeviceCredentials.ValidateIdentifier(Required(args, "--key-id"));
        ReleaseSidecar.Segment(keyId);
        var client = Required(args, "--client");
        ReleaseSidecar.Segment(client);
        var label = Has(args, "--address") ? Required(args, "--address") : null;
        if (label is not null && !EnrollmentAddressLabel.IsIpv4(label))
            throw new CliArgumentException("--address requires an IPv4 address in dotted decimal format.");
        var output = Path.Combine(Path.GetFullPath(Required(args, "--output")),
            client + (label is null ? "" : "@" + label) + ".enroll.json");
        var overwrite = Has(args, "--force");
        RefuseExistingEnrollmentOutput(output, overwrite);

        string publicPem;
        try { publicPem = EnrollmentPublicKey(name, keyId, layout).PublicKeyPem; }
        catch (CredentialPathAdvice) { throw; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or CryptographicException or JsonException or InvalidDataException)
        {
            // OS and JSON errors can contain the credential path. Keep this diagnostic local and fixed.
            Console.Error.WriteLine("Device credential is unavailable, unsafe, or belongs to a different key ID. Check permissions and the requested key ID.");
            return 1;
        }

        await JsonFiles.WriteAsync(output, CreateEnrollmentBundle(client, keyId, publicPem), overwrite);
        Console.WriteLine("Public enrollment bundle written. Transfer it to the distribution server administrator.");
        return 0;
    }

    internal static DeviceEnrollmentBundle CreateEnrollmentBundle(string client, string keyId, string publicPem) => new(1, client, keyId, publicPem,
        Dns.GetHostName(), NetworkInterface.GetAllNetworkInterfaces()
            .Where(adapter => adapter.OperationalStatus == OperationalStatus.Up)
            .SelectMany(adapter => adapter.GetIPProperties().UnicastAddresses)
            .Select(entry => entry.Address)
            .Where(address => address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(address))
            .Where(address => !(address.GetAddressBytes() is [169, 254, _, _]))
            .Select(address => address.ToString()).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray(), DateTimeOffset.UtcNow);

    internal static DevicePublicKey EnrollmentPublicKey(string name, string keyId, ManagedLauncherPathLayout? layout, bool create = true,
        bool allowLegacyName = false)
    {
        DevicePrivateKey existing;
        try { existing = DeviceCredentials.ReadForCurrentSession(name, layout); }
        catch (IOException error) when (create && DeviceAuthenticationDiagnostics.IsMissing(error))
        {
            try { return DeviceCredentials.Generate(name, keyId, layout); }
            catch (IOException) when (File.Exists(DeviceCredentials.PathFor(name, layout)))
            { existing = DeviceCredentials.ReadForCurrentSession(name, layout); }
        }
        if (!string.Equals(existing.KeyId, keyId, StringComparison.Ordinal))
        {
            if (!allowLegacyName)
                throw new InvalidDataException("Existing device credential has a different key ID.");
            if (!string.Equals(existing.KeyId, name, StringComparison.Ordinal))
                throw new CliArgumentException("이 이름에는 다른 ID의 서명키가 있습니다. 기존 키를 보관하고 운영자와 확인한 다른 PC 이름을 입력하세요.");
        }
        using var key = ECDsa.Create();
        key.ImportFromPem(existing.PrivateKeyPem);
        return new(existing.SchemaVersion, existing.KeyId, key.ExportSubjectPublicKeyInfoPem());
    }

    internal static async Task<int> RunEnrollmentWizardAsync(string[] args, TextWriter? output = null,
        Func<string, EnrollmentShortcuts>? finishShortcuts = null, TextReader? input = null)
    {
        output ??= Console.Out;
        var names = args[0] switch
        {
            "prepare" => new[] { "--profile", "--name", "--output" },
            "finish" or "reset" => new[] { "--profile", "--session", "--output" },
            _ => throw new CliArgumentException("enroll prepare, enroll finish, enroll reset의 등록 옵션을 확인하세요.")
        };
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 1; index < args.Length; index += 2)
        {
            if (index + 1 >= args.Length || !(names.Contains(args[index], StringComparer.OrdinalIgnoreCase) ||
                    args[0] == "reset" && args[index].Equals("--rejection", StringComparison.OrdinalIgnoreCase)) ||
                string.IsNullOrWhiteSpace(args[index + 1]) || args[index + 1].StartsWith("--", StringComparison.Ordinal) ||
                !options.TryAdd(args[index], args[index + 1])) throw new CliArgumentException("등록 옵션에 잘못된 값이나 중복이 있습니다. --help에서 사용법을 확인하세요.");
        }
        if (!names.All(options.ContainsKey))
            throw new CliArgumentException("등록에 필요한 옵션을 모두 지정하세요. 완료할 때는 승인된 원본 프로필을 --profile에 지정하세요. 옵션은 --help에서 확인하세요.");
        if (args[0] == "prepare")
        {
            var prepared = await EnrollmentWizard.PrepareAsync(options["--profile"], options["--name"], options["--output"]);
            output.WriteLine($"이 공개 요청 파일만 관리자에게 전달하세요. {prepared.RequestPath}");
            output.WriteLine($"완료할 때 사용할 세션 파일은 이 PC에 보관하세요. {prepared.SessionPath}");
            if (!prepared.HasObservation) output.WriteLine("등록 요청이 서버에 도달한 주소를 확인하지 못했습니다. 관리자에게 허용 IP 확인을 요청하세요.");
            return 0;
        }
        if (args[0] == "reset")
        {
            var digest = await EnrollmentWizard.ReadResetDigestAsync(options["--session"]);
            output.WriteLine(EnrollmentWizard.ResetConfirmation);
            if (await (input ?? Console.In).ReadLineAsync() != "y") return 1;
            await EnrollmentWizard.ResetAsync(options["--profile"], options["--session"], options["--output"], digest,
                options.GetValueOrDefault("--rejection"));
            output.WriteLine("이전 요청을 초기화했습니다. enroll prepare에서 새 PC 이름을 지정하세요.");
            return 0;
        }
        var result = await EnrollmentWizard.FinishAsync(options["--profile"], options["--session"], options["--output"],
            finishShortcuts: finishShortcuts);
        output.WriteLine($"진단 보고서 {result.ReportPath}");
        var message = result.Confirmed ? "등록을 확인하고 런처 구성을 저장했습니다." :
            "등록을 확인하지 못했습니다. 진단 보고서와 관리자 등록 상태를 확인한 뒤 같은 enroll finish 명령을 다시 실행하세요.";
        output.WriteLine(message);
        if (!result.Confirmed) OperatorTerminalLog.WriteFailure(message);
        if (result.ShortcutNotice is not null) output.WriteLine(result.ShortcutNotice);
        return result.Confirmed ? 0 : 1;
    }

    private static async Task<int> FinishEnrollmentAsync(string[] args, string storage)
    {
        var output = Path.GetFullPath(Required(args, "--output"));
        var reportPath = output + ".doctor.json";
        var overwrite = Has(args, "--force");
        RefuseExistingEnrollmentOutput(output, overwrite);
        RefuseExistingEnrollmentOutput(reportPath, overwrite);
        var managed = storage == "managed";
        var suppliedKey = Required(args, "--public-key");
        var publicPath = managed ? ManagedEnrollmentTrust.FixedPath(suppliedKey, ManagedLauncherPathLayout.SystemDefault().ConfigRoot) : Path.GetFullPath(suppliedKey);
        var extension = Path.GetExtension(output.TrimEnd(' ', '.'));
        if (string.Equals(publicPath, output, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(publicPath, reportPath, StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".keycred", StringComparison.OrdinalIgnoreCase) || extension.Equals(".cred", StringComparison.OrdinalIgnoreCase))
            throw new CliArgumentException("Use a separate output for enrollment configuration.");
        using (var stream = managed ? ManagedEnrollmentTrust.OpenVerified(publicPath) : File.OpenRead(publicPath))
        using (var key = ECDsa.Create())
        {
            if (stream.Length > 4096) throw new InvalidDataException("Expected a release signing public key PEM.");
            using var reader = new StreamReader(stream);
            var pem = (await reader.ReadToEndAsync()).Trim();
            if (!PemEncoding.TryFind(pem, out var fields) || fields.Location.GetOffsetAndLength(pem.Length) != (0, pem.Length) ||
                !pem.AsSpan()[fields.Label].SequenceEqual("PUBLIC KEY"))
                throw new InvalidDataException("Expected a release signing public key PEM.");
            key.ImportFromPem(pem);
        }

        var config = LauncherConfigurationTemplates.Distribution(new DistributionTemplateOptions(
            ServerUrl: Required(args, "--server-url"), ProjectId: Required(args, "--project-id"),
            Platform: Required(args, "--platform"), DeploymentMode: storage == "managed" ? "managed-agent" : "portable",
            CredentialName: Required(args, "--credential-name"), SigningKeyId: Required(args, "--signing-key-id"), PublicKeyPath: publicPath));
        await JsonFiles.WriteAsync(output, config, overwrite);

        // In managed mode the existing doctor goes through the Agent. It cannot attest that
        // this config is the one loaded by the service, even if IPC returns a healthy result.
        var doctor = await LauncherDoctor.RunAsync(output, online: true);
        var sanitized = JsonSerializer.Deserialize<JsonElement>(DiagnosticRedactor.Redact(JsonSerializer.Serialize(doctor, JsonFiles.Options)));
        if (config.IsManagedDeployment)
        {
            await JsonFiles.WriteAsync(reportPath, new { Status = "deferred", Reason = "Agent not yet reloaded", Doctor = sanitized }, overwrite);
            Console.WriteLine("Agent configuration and deferred doctor report written. Have the administrator reload the update service and run doctor --online using the managed client configuration.");
            return 0;
        }
        await JsonFiles.WriteAsync(reportPath, sanitized, overwrite);
        Console.WriteLine(doctor.Healthy ? "Configuration written. Online doctor passed." : "Configuration written. Online doctor failed. See the saved report.");
        return doctor.Healthy ? 0 : 1;
    }

    private static void RefuseExistingEnrollmentOutput(string path, bool overwrite)
    {
        if (Directory.Exists(path) || !overwrite && File.Exists(path))
            throw new IOException("Enrollment output already exists. Use a new path or explicit --force for a file.");
    }
}
