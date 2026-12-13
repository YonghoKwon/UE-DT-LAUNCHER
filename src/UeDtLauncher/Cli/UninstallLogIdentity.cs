using System.Text.Json;
using System.Text.RegularExpressions;

namespace UeDtLauncher;

internal sealed partial class UninstallLogIdentity(string configuration, string pcName)
{
    private bool matchedPath;
    private bool matchedName;
    internal bool OtherRegistration { get; private set; }
    internal bool MatchesRegistration => matchedPath && matchedName && !OtherRegistration;

    internal void Read(string text)
    {
        if (TryReadJson(text)) return;
        foreach (var line in text.Split('\n'))
        {
            if (TryReadJson(line)) continue;
            var field = LogField().Match(line);
            if (field.Success) Add(field.Groups["key"].Value, field.Groups["value"].Value.Trim().Trim('"'));
        }
    }

    private bool TryReadJson(string text)
    {
        if (!text.AsSpan().TrimStart().StartsWith("{")) return false;
        try
        {
            using var json = JsonDocument.Parse(text);
            Visit(json.RootElement);
            return true;
        }
        catch (JsonException) { return false; }
    }

    private void Visit(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Array)
            foreach (var entry in value.EnumerateArray()) Visit(entry);
        if (value.ValueKind != JsonValueKind.Object) return;
        foreach (var field in value.EnumerateObject())
        {
            if (field.Value.ValueKind == JsonValueKind.String) Add(field.Name, field.Value.GetString()!);
            else Visit(field.Value);
        }
    }

    private void Add(string field, string value)
    {
        if (value.Length == 0) return;
        switch (field.ToLowerInvariant())
        {
            case "configuration" or "configurationpath" or "config" or "configpath" or "설정 경로":
                if (!Path.IsPathFullyQualified(value)) return;
                if (SafePath.FileSystemComparer.Equals(configuration, value)) matchedPath = true;
                else OtherRegistration = true;
                break;
            case "pcname" or "clientid" or "credentialname" or "등록 pc 이름":
                if (!DeviceCredentials.IsIdentifier(value)) return;
                if (string.Equals(pcName, value, StringComparison.OrdinalIgnoreCase)) matchedName = true;
                else OtherRegistration = true;
                break;
        }
    }

    [GeneratedRegex(@"\A\s*(?<key>configurationPath|configuration|configPath|config|pcName|clientId|credentialName|설정 경로|등록 PC 이름)\s*[:=]\s*(?<value>.+?)\s*\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LogField();
}
