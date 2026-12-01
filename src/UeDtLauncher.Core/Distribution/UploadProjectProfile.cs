using System.Text.Json;
using System.Text.Json.Serialization;

namespace UeDtLauncher;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed class UploadProjectProfile
{
    public int SchemaVersion { get; init; } = 1;
    public string? ProjectId { get; init; }
    public string? DisplayName { get; init; }
    public string? Platform { get; init; }
    public string? PayloadRoot { get; init; }
    public string? EntryPoint { get; init; }
    public List<string>? ExecutablePaths { get; init; }
    public string? Environment { get; init; }
    public string? Channel { get; init; }
    public string? HeroPath { get; init; }
    public string? ThumbnailPath { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, UploadBuildTrack>? BuildTracks { get; init; }

    public static Task InitializeAsync(string output, bool force) =>
        JsonFiles.WriteAsync(output, new UploadProjectProfile(), force);

    public static UploadProjectProfile Parse(ReadOnlyMemory<byte> bytes)
    {
        using var document = JsonDocument.Parse(bytes);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new JsonException();

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in document.RootElement.EnumerateObject())
            if (!names.Add(property.Name)) throw new JsonException();

        var profile = document.RootElement.Deserialize<UploadProjectProfile>(JsonFiles.Options)!;
        if (profile.SchemaVersion != 1 || profile.ExecutablePaths?.Any(path => path is null) == true)
            throw new JsonException();
        if (document.RootElement.EnumerateObject().FirstOrDefault(property =>
                property.Name.Equals("buildTracks", StringComparison.OrdinalIgnoreCase)).Value is { ValueKind: JsonValueKind.Object } tracks)
        {
            var builds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in tracks.EnumerateObject())
            {
                if (row.Name is not (UnrealPackageBuild.Shipping or UnrealPackageBuild.Development) ||
                    !builds.Add(row.Name) || row.Value.ValueKind != JsonValueKind.Object ||
                    row.Value.EnumerateObject().Select(property => property.Name)
                        .Distinct(StringComparer.OrdinalIgnoreCase).Count() != row.Value.EnumerateObject().Count())
                    throw new JsonException();
                var track = profile.BuildTracks![row.Name];
                if (!KnownValues.Environments.Contains(track.Environment) || !KnownValues.Channels.Contains(track.Channel))
                    throw new JsonException();
            }
        }
        return profile;
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record UploadBuildTrack(string Environment, string Channel);
