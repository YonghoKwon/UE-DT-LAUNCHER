using System.Security.Cryptography;
using System.Text;

namespace UeDtLauncher;

internal static class WindowsPortableSupportFiles
{
    internal const string Preparation = "prepare-launcher-folder.ps1";
    internal const string Update = "uedt-update.ps1";
    internal const string Uninstall = "uninstall-launcher.cmd";
    private const string ErrorFallback =
        "    & ([ScriptBlock]::Create((Get-Content -LiteralPath (Join-Path $PSScriptRoot 'operator-error.ps1') -Raw -Encoding UTF8))) @args";

    // Byte hashes of the scripts in the approved 1.2.1 portable ZIPs.
    private const string LegacyPreparation = "BEDC66D02D53359F67CF9B4D07EF7939DC96EEF0891798D7A17FFD3C8C845B0E";
    private const string LegacyUpdate = "F01E76090D25872764533A61F2C75305F6A5E292D9014FDF99FE0C48141B9397";
    private static readonly Lazy<HashSet<string>> PreparationHashes = new(() => Hashes(Preparation, LegacyPreparation));
    private static readonly Lazy<HashSet<string>> UpdateHashes = new(() => Hashes(Update, LegacyUpdate));
    private static readonly Lazy<HashSet<string>> UninstallHashes = new(() => PlainHashes(Uninstall));

    internal static bool Matches(string name, string sha256) => name switch
    {
        Preparation => PreparationHashes.Value.Contains(sha256),
        Update => UpdateHashes.Value.Contains(sha256),
        Uninstall => UninstallHashes.Value.Contains(sha256),
        _ => false
    };

    private static HashSet<string> PlainHashes(string name)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entry = Read("PortableSupport." + name);
        foreach (var text in new[] { entry, entry.ReplaceLineEndings("\n"), entry.ReplaceLineEndings("\r\n") })
            result.Add(Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(text))));
        return result;
    }

    private static HashSet<string> Hashes(string name, string legacy)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { legacy };
        // WindowsPackaging.psm1 embeds the ACL and error sources, then writes UTF-8 with a BOM.
        // Accept both source checkout line-ending styles, without normalizing installed files.
        var entry = Read("PortableSupport." + name);
        var acl = Read("PortableSupport.WindowsLauncherFolderAcl.cs");
        var error = Read("OperatorError.ps1");
        Add(entry, acl, error);
        foreach (var endOfLine in new[] { "\n", "\r\n" })
        {
            string Normalize(string value) => value.ReplaceLineEndings(endOfLine);
            Add(Normalize(entry), Normalize(acl), Normalize(error));
        }
        return result;

        void Add(string template, string aclSource, string errorSource)
        {
            var text = template.Replace("__UE_DT_ACL_SOURCE__", aclSource, StringComparison.Ordinal)
                .Replace(ErrorFallback, errorSource, StringComparison.Ordinal);
            result.Add(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("\uFEFF" + text))));
        }
    }

    private static string Read(string name)
    {
        using var resource = typeof(WindowsPortableSupportFiles).Assembly.GetManifestResourceStream("UeDtLauncher." + name)
            ?? throw new InvalidOperationException("휴대용 설치 보조 파일의 원본을 읽을 수 없습니다.");
        using var reader = new StreamReader(resource);
        return reader.ReadToEnd();
    }
}
