namespace UeDtLauncher;

public static class UnrealPackageBuild
{
    internal const string Shipping = "shipping";
    internal const string Development = "development";

    internal static void Validate(string? build)
    {
        if (build is not (null or Shipping or Development))
            throw new InvalidDataException("Build must be shipping or development.");
    }

    public static (string Environment, string Channel) DefaultTrack(string build) =>
        build == Shipping ? ("prod", "stable") : ("dev", "beta");

    internal sealed record Layout(string? Root, string Build, string Platform, string EntryPoint, string Binary);

    internal static Layout? Detect(IEnumerable<string> files, string? requestedBuild, string? requestedPlatform,
        bool required)
    {
        Validate(requestedBuild);
        var all = files.Select(Candidate).OfType<Layout>().ToArray();
        if (all.Length == 0)
        {
            if (!required) return null;
            throw new CliArgumentException("No matching Unreal Shipping or Development binary found under <project>/Binaries/<platform>.");
        }
        if (Mixed(all))
            throw new CliArgumentException("Unreal package has multiple matching binaries from both Shipping and Development. " +
                "Package a single build before continuing. Candidates: " + Summary(all));
        var candidates = all.Where(item => (requestedBuild is null || item.Build == requestedBuild) &&
            (requestedPlatform is null || item.Platform.Equals(requestedPlatform, StringComparison.OrdinalIgnoreCase))).ToArray();
        return candidates.Length switch
        {
            1 => candidates[0],
            0 => throw new CliArgumentException("The Unreal package does not match the requested build or platform. Candidates: " + Summary(all)),
            _ => throw new CliArgumentException("Unreal package has multiple matching binaries. " +
                "Use --platform if candidates differ by platform, or package one project and binary. Candidates: " + Summary(candidates))
        };
    }

    private static bool Mixed(IReadOnlyList<Layout> layouts) =>
        layouts.Count > 1 && layouts.Any(item => item.Build != layouts[0].Build);

    private static string Summary(IReadOnlyList<Layout> candidates) => string.Join(", ", candidates.Take(4)
        .Select(item => $"[{item.Build}/{item.Platform}] " + (item.Root is null ? "" : item.Root + "/") + item.Binary)) +
        (candidates.Count > 4 ? $" (+{candidates.Count - 4} more)" : "");

    internal static Layout? Candidate(string file)
    {
        if (!file.Contains("/Binaries/", StringComparison.OrdinalIgnoreCase)) return null;
        var parts = file.Split('/');
        if (parts.Length is not (4 or 5)) return null;
        var offset = parts.Length - 4;
        var windows = parts[offset + 2].Equals("Win64", StringComparison.OrdinalIgnoreCase);
        var comparison = windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!parts[offset + 1].Equals("Binaries", comparison) ||
            !windows && parts[offset + 2] != "Linux") return null;

        var extension = windows ? ".exe" : "";
        var shippingSuffix = windows ? "-Win64-Shipping.exe" : "-Linux-Shipping";
        var name = parts[^1];
        var project = parts[offset];
        var development = name.Equals(project + extension, comparison);
        var shipping = !development && name.Length > shippingSuffix.Length && name.EndsWith(shippingSuffix, comparison);
        if (!shipping && !development) return null;
        var executable = shipping ? name[..^shippingSuffix.Length] : project;
        return new(offset == 0 ? null : parts[0], shipping ? Shipping : Development, windows ? "windows-x64" : "linux-x64",
            executable + (windows ? ".exe" : ".sh"), string.Join('/', parts, offset, 4));
    }

    internal static void ValidateDistribution(ReleaseSidecar release, IReadOnlyList<Layout> layouts)
    {
        if (Mixed(layouts))
            throw new InvalidDataException("Package contains both Shipping and Development binaries. Submit one build per package.");
        var actual = layouts.FirstOrDefault()?.Build;
        if (release.Build is not null && actual is not null && release.Build != actual)
            throw new InvalidDataException("Declared build differs from the detected Unreal binary.");
        if (UsesGeneralTrack(actual ?? release.Build, release.Environment, release.Channel))
            throw new InvalidDataException("Development packages cannot use prod/stable. Submit the Development build to dev/beta or another restricted track.");
    }

    internal static bool UsesGeneralTrack(string? build, string environment, string channel) =>
        build == Development && environment.Equals("prod", StringComparison.OrdinalIgnoreCase) &&
        channel.Equals("stable", StringComparison.OrdinalIgnoreCase);
}
