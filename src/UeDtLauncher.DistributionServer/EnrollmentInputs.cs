using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace UeDtLauncher.Distribution;

internal sealed class EnrollmentInputException(IReadOnlyList<string> issues) : Exception("Enrollment inputs failed validation.")
{
    internal IReadOnlyList<string> Issues { get; } = issues;
}

internal sealed record EnrollmentOptions(string Config, string Folder, string AddressSource, List<string> Grants, bool DryRun, bool AllowUpload = false,
    string? Request = null, string? Address = null, string? Confirmation = null, string? DisplayedRequestSha256 = null,
    string? DisplayedRequestIdentity = null, bool ArchiveInboxRequest = false, bool IncludeLauncherTrack = true)
{
    internal static EnrollmentOptions Parse(string[] args)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        var grants = new List<string>();
        for (var index = 0; index < args.Length; index++)
        {
            var option = args[index];
            if (option == "--error-details") continue;
            if (option == "--dry-run" && options.TryAdd(option, "")) continue;
            if (option == "--allow-upload" && options.TryAdd(option, "")) continue;
            if (option == "--no-launcher-track" && options.TryAdd(option, "")) continue;
            if (option is not ("--config" or "--from" or "--grant" or "--address-source" or "--request" or "--address" or "--confirm"))
                throw new EnrollmentInputException(["Unknown or duplicate option. See client-enroll --help."]);
            if (index + 1 >= args.Length || string.IsNullOrWhiteSpace(args[index + 1]) || args[index + 1].StartsWith("--", StringComparison.Ordinal))
                throw new EnrollmentInputException([$"Value required after {option}."]);
            var value = args[++index];
            if (option == "--grant") grants.Add(value);
            else if (!options.TryAdd(option, value)) throw new EnrollmentInputException([$"Duplicate option {option}."]);
        }
        var dry = options.ContainsKey("--dry-run");
        var upload = options.ContainsKey("--allow-upload");
        var request = options.GetValueOrDefault("--request");
        var address = options.GetValueOrDefault("--address");
        var confirmation = options.GetValueOrDefault("--confirm");
        var includeLauncher = !options.ContainsKey("--no-launcher-track");
        if (!options.TryGetValue("--config", out var config) || !includeLauncher && grants.Count == 0)
            throw new EnrollmentInputException(["--config와 허용할 트랙을 지정하세요. 런처 트랙은 기본으로 포함됩니다."]);
        if (request is not null)
        {
            if (options.ContainsKey("--from") || options.ContainsKey("--address-source") || dry == (confirmation is not null))
                throw new EnrollmentInputException(["--request에는 --dry-run 또는 --confirm 중 하나를 지정하세요."]);
            if (address is null) throw new EnrollmentInputException(["별도로 확인한 허용 IP/CIDR을 --address에 지정하세요."]);
            return new(config, "", "", grants, dry, upload, request, address, confirmation, IncludeLauncherTrack: includeLauncher);
        }
        if (!options.TryGetValue("--from", out var folder) || address is not null || confirmation is not null)
            throw new EnrollmentInputException(["등록 요청 폴더를 --from에 지정하세요."]);
        var source = options.GetValueOrDefault("--address-source", "observed");
        if (source != "observed" && !(source.StartsWith("file:", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(source[5..])))
            throw new EnrollmentInputException(["--address-source must be observed or file:<csv>."]);
        return new(config, folder, source, grants, dry, upload, IncludeLauncherTrack: includeLauncher);
    }
}

internal sealed record EnrollmentCandidate(int Number, DeviceEnrollmentBundle Bundle, List<string> Addresses,
    IReadOnlyList<string>? AddressLabels = null, string? ServerObservedAddress = null, string? RequestSha256 = null);

internal sealed record EnrollmentInputs(List<EnrollmentCandidate> Candidates, List<ReleaseGrant> Grants, List<string> Errors,
    bool AllowUpload = false, bool LauncherTrackIsImplicit = false)
{
    internal const string LauncherTrack = "ue-dt-launcher:prod:stable";
    internal const int MaxBundles = 1000;
    private const int MaxBundleBytes = 16 * 1024;

    internal static async Task<EnrollmentCandidate> ReadRequestAsync(DistributionSettings settings, string path, string? address,
        string? expectedIdentity = null)
    {
        var (bundle, label, requestSha256, identity, _) = await ReadBundleAsync(path, expectedIdentity is not null);
        if (expectedIdentity is not null && identity != expectedIdentity)
            throw new EnrollmentInputException(["처음 표시한 등록 요청 파일이 교체되었습니다. 요청을 다시 선택하세요."]);
        var observed = await EnrollmentObservations.VerifyAsync(settings, bundle);
        if (address is not null)
        {
            try { ValidateAddress(address); }
            catch (Exception ex) when (ex is FormatException or InvalidDataException or ArgumentException)
            { throw new EnrollmentInputException(["허용 주소는 정규 형식의 IP 또는 CIDR로 입력하세요."]); }
        }
        return new(1, bundle, address is null ? [] : [address], label is null ? [] : [label], observed, requestSha256);
    }

    internal static async Task<EnrollmentInputs> ReadSingleAsync(DistributionSettings settings, EnrollmentOptions options)
    {
        var errors = new List<string>();
        var grants = ParseGrants(options.Grants, errors);
        var request = await ReadRequestAsync(settings, options.Request!, options.Address, options.DisplayedRequestIdentity);
        if (options.DisplayedRequestSha256 is not null && request.RequestSha256 != options.DisplayedRequestSha256)
            errors.Add("처음 표시한 등록 요청 파일이 바뀌었습니다. 요청과 주소를 처음부터 다시 확인하세요.");
        if (request.Addresses.Count == 0) errors.Add("별도로 확인한 허용 IP/CIDR을 입력하세요.");
        return WithDefaults([request], grants, errors, options);
    }

    internal static async Task<EnrollmentInputs> ReadAsync(EnrollmentOptions options)
    {
        var errors = new List<string>();
        var grants = ParseGrants(options.Grants, errors);
        var csv = options.AddressSource == "observed" ? null : await ReadAddressesAsync(options.AddressSource[5..], errors);
        var entries = Directory.EnumerateFiles(options.Folder, "*.enroll.json").Take(MaxBundles + 1).Order(StringComparer.Ordinal).ToArray();
        if (entries.Length is 0 or > MaxBundles)
            throw new EnrollmentInputException([$"Input folder must contain 1-{MaxBundles} enrollment bundles."]);

        var keyIds = new HashSet<string>(StringComparer.Ordinal);
        var clientIds = new HashSet<string>(StringComparer.Ordinal);
        var candidates = new List<EnrollmentCandidate>();
        for (var index = 0; index < entries.Length; index++)
        {
            var number = index + 1;
            try
            {
                var (bundle, fileLabel, _, _, _) = await ReadBundleAsync(entries[index]);
                if (!keyIds.Add(bundle.KeyId)) errors.Add($"Bundle {number}: duplicate key ID.");
                if (!clientIds.Add(bundle.ClientId)) errors.Add($"Bundle {number}: duplicate client ID.");
                var addresses = csv is null ? bundle.Ipv4Addresses.ToList() : csv.GetValueOrDefault(bundle.ClientId, []);
                if (addresses.Count == 0) errors.Add($"Bundle {number}: no address in the selected address source.");
                var folderName = Path.GetFileName(Path.TrimEndingDirectorySeparator(options.Folder));
                var folderLabel = AddressLabel(folderName, bundle.ClientId);
                candidates.Add(new(number, bundle, addresses.Distinct(StringComparer.Ordinal).ToList(),
                    new[] { fileLabel, folderLabel }.OfType<string>().Distinct(StringComparer.Ordinal).ToArray()));
            }
            catch (EnrollmentInputException invalid)
            {
                errors.AddRange(invalid.Issues.Select(issue => $"Bundle {number}: {issue}"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or CryptographicException or JsonException)
            {
                errors.Add($"Bundle {number}: invalid schema, identifiers or public key, or unreadable file.");
            }
        }
        return WithDefaults(candidates, grants, errors, options);
    }

    private static EnrollmentInputs WithDefaults(List<EnrollmentCandidate> candidates, List<ReleaseGrant> grants,
        List<string> errors, EnrollmentOptions options)
    {
        var implicitLauncher = options.IncludeLauncherTrack && !options.Grants.Contains(LauncherTrack, StringComparer.Ordinal);
        if (implicitLauncher) grants.Add(ParseGrant(LauncherTrack));
        return new(candidates, grants, errors, options.AllowUpload, implicitLauncher);
    }

    internal static async Task<(DeviceEnrollmentBundle Bundle, string? AddressLabel, string RequestSha256, string? Identity, DateTime ReceivedEstimate)>
        ReadBundleAsync(string path, bool captureIdentity = false)
    {
        var file = new FileInfo(path);
        if (!file.Name.EndsWith(".enroll.json", StringComparison.Ordinal))
            throw new InvalidDataException("Expected an .enroll.json bundle.");
        var (bytes, identity, modified) = await ReadBundleFileAsync(path, captureIdentity);
        using var json = JsonDocument.Parse(bytes);
        if (json.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Invalid bundle schema.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (json.RootElement.EnumerateObject().Any(property => !names.Add(property.Name))) throw new InvalidDataException("Duplicate bundle field.");
        var observation = json.RootElement.EnumerateObject().FirstOrDefault(p => p.Name.Equals("observation", StringComparison.OrdinalIgnoreCase));
        if (observation.Value.ValueKind == JsonValueKind.Object)
        {
            names.Clear();
            if (observation.Value.EnumerateObject().Any(property => !names.Add(property.Name))) throw new InvalidDataException("Duplicate observation field.");
        }
        var bundle = json.Deserialize<DeviceEnrollmentBundle>(JsonFiles.Options) ?? throw new InvalidDataException("Missing bundle.");
        if (bundle.ClientId is null || bundle.KeyId is null || bundle.PublicKeyPem is null || bundle.Ipv4Addresses is null ||
            string.IsNullOrWhiteSpace(bundle.HostName) || bundle.HostName.Length > 255 || bundle.HostName.Any(char.IsControl) ||
            bundle.CreatedAtUtc == default || bundle.CreatedAtUtc.Offset != TimeSpan.Zero)
            throw new InvalidDataException("Missing bundle fields.");

        ReleaseSidecar.Segment(bundle.ClientId);
        ReleaseSidecar.Segment(bundle.KeyId);
        var stem = file.Name[..^".enroll.json".Length];
        var label = AddressLabel(stem, bundle.ClientId);
        if (file.Name != bundle.ClientId + ".enroll.json" && (label is null || file.Name != bundle.ClientId + "@" + label + ".enroll.json"))
            throw new EnrollmentInputException(["File name does not match the client ID."]);
        var pem = bundle.PublicKeyPem.Trim();
        if (!PemEncoding.TryFind(pem, out var fields) || fields.Location.GetOffsetAndLength(pem.Length) != (0, pem.Length) ||
            !pem.AsSpan()[fields.Label].SequenceEqual("PUBLIC KEY"))
            throw new InvalidDataException("Expected one public PEM.");
        DeviceCredentials.ValidatePublic(new(bundle.SchemaVersion, bundle.KeyId, bundle.PublicKeyPem));

        if (bundle.Ipv4Addresses.Any(value => !IPAddress.TryParse(value, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork ||
            ip.ToString() != value || IPAddress.IsLoopback(ip) || ip.GetAddressBytes() is [169, 254, _, _]))
            throw new EnrollmentInputException(["Invalid observed IPv4 address."]);
        return (bundle, label, Convert.ToHexString(SHA256.HashData(bytes)), identity, modified);
    }

    internal static async Task<bool> MatchesBundleFileAsync(FileStream stream, string identity, string digest)
    {
        if (MaintenanceStorage.RegularFileIdentity(stream) != identity) return false;
        stream.Position = 0;
        return Convert.ToHexString(SHA256.HashData(await ReadBoundedAsync(stream, MaxBundleBytes))) == digest;
    }

    private static async Task<(byte[] Bytes, string? Identity, DateTime Modified)> ReadBundleFileAsync(string path, bool captureIdentity)
    {
        if (captureIdentity)
        {
            using var directory = EnrollmentDirectory.Open(Path.GetDirectoryName(path)!);
            await using var source = directory.OpenFile(Path.GetFileName(path));
            var identity = MaintenanceStorage.RegularFileIdentity(source);
            return (await ReadBoundedAsync(source, MaxBundleBytes), identity, File.GetLastWriteTimeUtc(source.SafeFileHandle));
        }
        var file = new FileInfo(path);
        if (file.LinkTarget is not null || (file.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new InvalidDataException("Linked or unavailable bundle.");
        await using var stream = OperatingSystem.IsLinux() ? LinuxFileAccess.OpenRegularRead(path) : File.OpenRead(path);
        return (await ReadBoundedAsync(stream, MaxBundleBytes), null, default);
    }

    private static string? AddressLabel(string name, string clientId)
    {
        var prefix = clientId + "@";
        if (!name.StartsWith(prefix, StringComparison.Ordinal)) return null;
        var suffix = name[prefix.Length..];
        return EnrollmentAddressLabel.IsIpv4(suffix) ? suffix : null;
    }

    private static List<ReleaseGrant> ParseGrants(List<string> values, List<string> errors)
    {
        var grants = new List<ReleaseGrant>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < values.Count; index++)
        {
            try
            {
                var grant = ParseGrant(values[index]);
                if (seen.Add(values[index])) grants.Add(grant);
            }
            catch (InvalidDataException) { errors.Add($"Grant {index + 1}: expected project:environment:channel with a known environment and channel."); }
        }
        return grants;
    }

    internal static ReleaseGrant ParseGrant(string value)
    {
        var fields = value.Split(':');
        if (fields.Length != 3 || !KnownValues.Environments.Contains(fields[1]) || !KnownValues.Channels.Contains(fields[2]))
            throw new InvalidDataException("Expected project:environment:channel.");
        ReleaseSidecar.Segment(fields[0]);
        return new ReleaseGrant { ProjectId = fields[0], Environment = fields[1], Channel = fields[2] };
    }

    private static async Task<Dictionary<string, List<string>>> ReadAddressesAsync(string path, List<string> errors)
    {
        var addresses = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        string content;
        try { content = new UTF8Encoding(false, true).GetString(await ReadBoundedAsync(path, 256 * 1024)); }
        catch (DecoderFallbackException)
        {
            errors.Add("Address CSV must use UTF-8.");
            return addresses;
        }
        using var reader = new StringReader(content);
        if (reader.ReadLine()?.TrimStart('\uFEFF') != "clientId,address")
        {
            errors.Add("Address CSV requires the header clientId,address.");
            return addresses;
        }
        var number = 1;
        while (reader.ReadLine() is { } row)
        {
            number++;
            if (string.IsNullOrWhiteSpace(row)) continue;
            var fields = row.Split(',', StringSplitOptions.TrimEntries);
            try
            {
                if (fields.Length != 2) throw new FormatException();
                var client = fields[0];
                ReleaseSidecar.Segment(client);
                var address = fields[1];
                ValidateAddress(address);
                if (!addresses.TryGetValue(client, out var list)) addresses.Add(client, list = []);
                list.Add(address);
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException or FormatException)
            {
                errors.Add($"Address CSV row {number}: expected client ID and canonical IP or CIDR.");
            }
        }
        return addresses;
    }

    private static void ValidateAddress(string address)
    {
        var separator = address.IndexOf('/');
        var literal = separator < 0 ? address : address[..separator];
        if (!IPAddress.TryParse(literal, out var ip) || ip.ToString() != literal || literal.Contains('%')) throw new FormatException();
        var network = AccessPolicyEvaluator.ParseNetwork(address);
        if (separator >= 0 && network.ToString() != address) throw new FormatException();
    }

    internal static async Task<byte[]> ReadBoundedAsync(string path, int limit)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 4096, FileOptions.Asynchronous);
        return await ReadBoundedAsync(stream, limit);
    }

    internal static async Task<byte[]> ReadBoundedAsync(FileStream stream, int limit)
    {
        if (stream.Length > limit) throw new InvalidDataException("Enrollment input exceeds size limit.");
        var bytes = new byte[checked((int)stream.Length)];
        await stream.ReadExactlyAsync(bytes);
        if (stream.ReadByte() != -1) throw new InvalidDataException("Enrollment input changed while reading.");
        return bytes;
    }
}
