using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace UeDtLauncher.Gui;

internal sealed partial class PortableInstallLocation
{
    // One receipt for the whole transition. The remaining private payload itself records
    // progress for an existing destination; no per-file operations are recorded.
    internal sealed record AdoptionIntent(string Root, string Layout, ReleaseSelection Release, string Generation,
        string Manifest, string SourceConfig, string PublishedConfig, string Work, LinuxFileAccess.Identity WorkIdentity,
        string StateWork, LinuxFileAccess.Identity StateWorkIdentity, LinuxFileAccess.Identity StateIdentity,
        LinuxFileAccess.Identity PayloadIdentity, LinuxFileAccess.Identity? ExistingRoot,
        LinuxFileAccess.Identity? ProjectIdentity);

    private static string AdoptionReceiptPath(LauncherConfig config, string physicalPath) =>
        SafePath.ResolveInsideChecked(config.StateRootDir, $"adoptions/{PortableInstallLocations.PathIdentity(physicalPath)}.json");

    [SupportedOSPlatform("linux")]
    internal static AdoptionIntent? PendingAdoption(LauncherConfig config, string configPath) =>
        ReadAdoptionReceipt(AdoptionReceiptPath(config, LinuxFileAccess.ResolveRealPath(configPath)));

    [SupportedOSPlatform("linux")]
    private static AdoptionIntent? ReadAdoptionReceipt(string path)
    {
        SafePath.EnsureNoReparsePoints("/", path);
        if (!File.Exists(path)) return null;
        using var input = LinuxFileAccess.OpenRegularRead(path);
        if (input.Length > 16 * 1024) throw new InvalidDataException("전환 미완료 기록의 크기가 한도를 넘었습니다.");
        var receipt = JsonSerializer.Deserialize<AdoptionIntent>(input, JsonFiles.Options);
        if (receipt is null || !Guid.TryParseExact(receipt.Generation, "N", out _) ||
            receipt.Layout is not ("simple" or "versioned") || receipt.Release is null ||
            string.IsNullOrWhiteSpace(receipt.Root) || LinuxAdoptionPath.Normalize(receipt.Root) != receipt.Root ||
            !IsDigest(receipt.SourceConfig) || !IsDigest(receipt.PublishedConfig) || !IsDigest(receipt.Manifest))
            throw new InvalidDataException("전환 미완료 기록을 확인할 수 없습니다.");
        receipt.Release.Validate();
        return receipt;

        static bool IsDigest(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
    }

    private string OriginalConfigurationDigest =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(_original)).ToLowerInvariant();

    private static string PublishedConfigurationDigest(JsonObject updated) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            JsonSerializer.SerializeToUtf8Bytes(updated, JsonFiles.Options))).ToLowerInvariant();
}
