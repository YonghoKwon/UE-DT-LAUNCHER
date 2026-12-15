using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace UeDtLauncher;

public sealed record DevicePublicKey(int SchemaVersion, string KeyId, string PublicKeyPem);
public sealed record DevicePrivateKey(int SchemaVersion, string KeyId, string PrivateKeyPem);
public sealed record CredentialInspection(string Type, string? KeyId, bool Ready, string Message);

public static class DeviceCredentials
{
    public static ManagedLauncherPathLayout? StorageLayout(string storage)
    {
        if (storage is not ("managed" or "portable")) throw new ArgumentException("--storage must be managed or portable.");
        if (storage == "managed" || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("UE_DT_AGENT_DATA_ROOT"))) return null;
        var root = OperatingSystem.IsLinux() ? LinuxUserData.LauncherRoot() :
            OperatingSystem.IsWindows() ? WindowsPortableStorage.LocalDataRoot() :
            LauncherSlotPaths.Default(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UE-DT Launcher"));
        return new(root, Path.Combine(root, "config"), Path.Combine(root, "state"), Path.Combine(root, "apps"), Path.Combine(root, "logs"), Path.Combine(root, "credentials"));
    }
    internal static ManagedLauncherPathLayout? StorageLayout(LauncherConfig config) => config.SchemaVersion == 3 && !config.IsManagedDeployment ? StorageLayout("portable") : null;
    internal static bool IsIdentifier(string? value) => value is not null &&
        Regex.IsMatch(value, "\\A[A-Za-z0-9][A-Za-z0-9._-]{0,63}\\z", RegexOptions.CultureInvariant);

    public static string ValidateIdentifier(string value)
    {
        if (!IsIdentifier(value))
            throw new ArgumentException("Credential and key identifiers require 1-64 letters, digits, '.', '_' or '-'.");
        return value;
    }

    internal static string PathFor(string name, ManagedLauncherPathLayout? layout = null) =>
        Path.Combine((layout ?? ManagedLauncherPathLayout.Current()).CredentialRoot, ValidateIdentifier(name) + ".keycred");

    public static DevicePublicKey Generate(string name, string keyId, ManagedLauncherPathLayout? layout = null)
    {
        ValidateIdentifier(keyId);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new DevicePrivateKey(1, keyId, key.ExportPkcs8PrivateKeyPem()), JsonFiles.Options);
        try
        {
            var path = PathFor(name, layout);
            if (OperatingSystem.IsLinux()) LinuxCredentialDirectories.Prepare(path, creating: true);
            ProtectedCredentialFile.Write(path, bytes, managed: IsManaged(layout), replace: false);
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
        return new DevicePublicKey(1, keyId, key.ExportSubjectPublicKeyInfoPem());
    }

    public static DevicePrivateKey Read(string name, ManagedLauncherPathLayout? layout = null)
    {
        var bytes = ProtectedCredentialFile.Read(PathFor(name, layout), IsManaged(layout));
        try
        {
            var value = JsonSerializer.Deserialize<DevicePrivateKey>(bytes, JsonFiles.Options)
                ?? throw new InvalidDataException("Invalid device credential.");
            ValidateIdentifier(value.KeyId);
            if (value.SchemaVersion != 1) throw new InvalidDataException("Unsupported device credential.");
            using var key = ECDsa.Create(); key.ImportFromPem(value.PrivateKeyPem);
            ValidateCurve(key);
            if (key.ExportParameters(true).D is null) throw new CryptographicException("Private key required.");
            return value;
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    internal static void PublishEnrollmentKey(string pendingName, string name, ManagedLauncherPathLayout? layout)
    {
        if (CredentialStore.Exists(name, layout))
            throw new CliArgumentException("이 PC 이름으로 저장된 Bearer 자격이 있습니다. 관리자에게 등록을 확인해 달라고 요청하세요.");
        var expected = ReadForCurrentSession(pendingName, layout);
        var path = PathFor(name, layout);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(expected, JsonFiles.Options);
        try
        {
            if (!File.Exists(path))
            {
                try { ProtectedCredentialFile.Write(path, bytes, managed: IsManaged(layout), replace: false); return; }
                catch (IOException) when (File.Exists(path)) { }
            }
            if (ReadForCurrentSession(name, layout) != expected)
                throw new CliArgumentException("이 PC 이름으로 다른 서명키가 저장돼 있습니다. 관리자에게 등록을 확인해 달라고 요청하세요.");
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    internal static DevicePrivateKey ReadForCurrentSession(string name, ManagedLauncherPathLayout? layout)
    {
        if (OperatingSystem.IsLinux()) LinuxCredentialDirectories.Prepare(PathFor(name, layout));
        try { return Read(name, layout); }
        catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows() && layout is not null &&
            SafePath.FileSystemComparer.Equals(layout.InstallRoot, WindowsPortableStorage.LocalDataRoot()))
        {
            WindowsPortableStorage.RepairOwnedFile(PathFor(name, layout), requireProtectedAcl: true);
            return Read(name, layout);
        }
    }

    public static void ValidatePublic(DevicePublicKey value)
    {
        ValidateIdentifier(value.KeyId);
        if (value.SchemaVersion != 1 || value.PublicKeyPem.Length > 4096 || value.PublicKeyPem.Contains("PRIVATE", StringComparison.Ordinal))
            throw new InvalidDataException("Only a schema 1 device public key may be registered.");
        using var key = ECDsa.Create(); key.ImportFromPem(value.PublicKeyPem); ValidateCurve(key);
    }

    internal static void ValidateCurve(ECDsa key)
    {
        if (key.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7")
            throw new CryptographicException("Device keys must use P-256.");
    }

    internal static bool IsManaged(ManagedLauncherPathLayout? layout) => layout is null &&
        string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("UE_DT_AGENT_DATA_ROOT"));

    public static CredentialInspection Inspect(string name, ManagedLauncherPathLayout? layout = null)
    {
        try
        {
            if (File.Exists(PathFor(name, layout)))
            {
                var key = Read(name, layout);
                return new("request-signature-v1", key.KeyId, true, "Protected device key is readable by this identity.");
            }
            var token = CredentialStore.Read(name, layout);
            return new("bearer", null, !string.IsNullOrEmpty(token), token is null ? "Credential is missing." : "Protected token is readable by this identity.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException or InvalidDataException)
        { return new("unknown", null, false, "Credential format, ownership or access validation failed."); }
    }

    public static string RepairPermissions(string name, bool apply, ManagedLauncherPathLayout? layout = null)
    {
        var keyPath = PathFor(name, layout);
        var tokenPath = Path.ChangeExtension(keyPath, ".cred");
        if (File.Exists(keyPath) && File.Exists(tokenPath)) throw new InvalidOperationException("Name identifies both a key and token; use distinct names before permission repair.");
        var path = File.Exists(keyPath) ? keyPath : tokenPath;
        return ProtectedCredentialFile.RepairLinux(path, IsManaged(layout), apply);
    }

    public static void Delete(string name, ManagedLauncherPathLayout? layout = null)
    {
        var path = PathFor(name, layout);
        LauncherSlotPaths.CheckWrite(path);
        if (!File.Exists(path)) { CredentialStore.Delete(name, layout); return; }
        if (CredentialStore.Exists(name, layout)) throw new InvalidOperationException("Name identifies both a key and token; use distinct names.");
        _ = Read(name, layout); // Do not remove a link or a file with unsafe ownership.
        File.Delete(path);
    }
}
