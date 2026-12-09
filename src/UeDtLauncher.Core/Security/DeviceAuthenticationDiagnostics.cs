using System.ComponentModel;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace UeDtLauncher;

public sealed record DeviceAuthenticationIdentity(string CredentialName, string KeyId, string? StoredName = null)
{
    internal bool IsValid => DeviceCredentials.IsIdentifier(CredentialName) &&
        DeviceCredentials.IsIdentifier(KeyId) && (StoredName is null || DeviceCredentials.IsIdentifier(StoredName));
}

internal sealed class DeviceAuthenticationException(
    string code, DeviceAuthenticationIdentity? identity = null, HttpStatusCode? status = null)
    : HttpRequestException("Device authentication check failed: " + code, null, status)
{
    internal string Code { get; } = code;
    internal DeviceAuthenticationIdentity? Identity { get; } = identity;
}

internal sealed class SigningKeyMismatchException(bool localKeyUnavailable = false)
    : CryptographicException("The configured publication key could not be matched.")
{
    internal bool LocalKeyUnavailable { get; } = localKeyUnavailable;
}

internal static class DeviceAuthenticationDiagnostics
{
    internal static DevicePrivateKey ReadCredential(LauncherConfig config)
    {
        var name = config.Security.CredentialName!;
        var layout = DeviceCredentials.StorageLayout(config);
        try { return DeviceCredentials.Read(name, layout); }
        catch (IOException ex) when (IsMissing(ex))
        {
            var matchingName = FindRenamedCredential(name, layout);
            if (matchingName is not null)
                throw new DeviceAuthenticationException("credential-name-mismatch", new(name, name, matchingName));
            throw new DeviceAuthenticationException("credential-missing");
        }
        catch (UnauthorizedAccessException)
        {
            throw new DeviceAuthenticationException("credential-access-denied");
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or CryptographicException or ArgumentException)
        {
            // Credential contents may appear in parser exceptions. Keep the failure message fixed.
            throw new DeviceAuthenticationException("credential");
        }
    }

    internal static bool IsMissing(IOException error) =>
        error is FileNotFoundException or DirectoryNotFoundException ||
        (OperatingSystem.IsLinux() && error.InnerException is Win32Exception { NativeErrorCode: 2 });

    private static string? FindRenamedCredential(string configuredName, ManagedLauncherPathLayout? layout)
    {
        // A matching embedded key ID supplies evidence. An unrelated credential, even the
        // only one in the store, is not a match. Never select a different file for signing.
        const int maxCandidates = 32;
        string? found = null;
        try
        {
            var directory = Path.GetDirectoryName(DeviceCredentials.PathFor(configuredName, layout))!;
            var candidates = ProtectedCredentialFile.ListDeviceCredentialNames(directory, DeviceCredentials.IsManaged(layout), maxCandidates + 1);
            if (candidates.Length > maxCandidates) return null;
            foreach (var name in candidates)
            {
                if (!DeviceCredentials.IsIdentifier(name) || name == configuredName) continue;
                DevicePrivateKey candidate;
                try { candidate = DeviceCredentials.Read(name, layout); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or CryptographicException or ArgumentException)
                { continue; }
                if (candidate.KeyId != configuredName) continue;
                if (found is not null) return null;
                found = name;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        { return null; }
        return found;
    }

    internal static void CheckPublicationKeys(LauncherConfig config)
    {
        // During key rotation an unavailable unused key must not block a usable configured key.
        var unavailable = false;
        foreach (var trusted in config.Security.TrustedSigningKeys)
        {
            try { using var key = OpenPublicationKey(trusted); return; }
            catch (SigningKeyMismatchException error) { unavailable |= error.LocalKeyUnavailable; }
        }
        throw new SigningKeyMismatchException(unavailable);
    }

    internal static ECDsa OpenPublicationKey(TrustedSigningKey trusted)
    {
        try { return ImportPublicationKey(File.ReadAllText(trusted.PublicKeyPath)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { throw new SigningKeyMismatchException(localKeyUnavailable: true); }
    }

    internal static async Task<ECDsa> OpenPublicationKeyAsync(string path, CancellationToken token)
    {
        try { return ImportPublicationKey(await File.ReadAllTextAsync(path, token).ConfigureAwait(false)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { throw new SigningKeyMismatchException(localKeyUnavailable: true); }
    }

    private static ECDsa ImportPublicationKey(string pem)
    {
        var key = ECDsa.Create();
        try
        {
            key.ImportFromPem(pem);
            return key;
        }
        catch (Exception ex) when (ex is ArgumentException or CryptographicException)
        {
            key.Dispose();
            throw new SigningKeyMismatchException(localKeyUnavailable: true);
        }
    }

    internal static DeviceAuthenticationIdentity? IdentityFrom(Exception error)
    {
        for (Exception? current = error; current is not null; current = current.InnerException)
        {
            var identity = current switch
            {
                DeviceAuthenticationException local => local.Identity,
                AgentOperationException agent => agent.AuthenticationIdentity,
                _ => null
            };
            if (identity is { IsValid: true }) return identity;
        }
        return null;
    }
}
