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

    internal static Layout Detect(IEnumerable<string> files, string? requestedBuild, string? requestedPlatform)
    {
        Validate(requestedBuild);
        var candidates = new List<Layout>();
        foreach (var file in files)
        {
            var parts = file.Split('/');
            if (parts.Length is not (4 or 5)) continue;
            var offset = parts.Length - 4;
            var windows = parts[offset + 2].Equals("Win64", StringComparison.OrdinalIgnoreCase);
            var comparison = windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (!parts[offset + 1].Equals("Binaries", comparison) ||
                !windows && parts[offset + 2] != "Linux") continue;
            var platform = windows ? "windows-x64" : "linux-x64";
            if (requestedPlatform is not null && !platform.Equals(requestedPlatform, StringComparison.OrdinalIgnoreCase)) continue;

            var extension = windows ? ".exe" : "";
            var shippingSuffix = windows ? "-Win64-Shipping.exe" : "-Linux-Shipping";
            var name = parts[^1];
            var project = parts[offset];
            var shipping = name.Length > shippingSuffix.Length && name.EndsWith(shippingSuffix, comparison);
            if (!shipping && !name.Equals(project + extension, comparison)) continue;
            var build = shipping ? Shipping : Development;
            if (requestedBuild is not null && build != requestedBuild) continue;
            var executable = shipping ? name[..^shippingSuffix.Length] : project;
            candidates.Add(new(offset == 0 ? null : parts[0], build, platform, executable + (windows ? ".exe" : ".sh"),
                string.Join('/', parts, offset, 4)));
        }
        return candidates.Count switch
        {
            1 => candidates[0],
            0 => throw new CliArgumentException("No matching Unreal Shipping or Development binary found under <project>/Binaries/<platform>."),
            _ => throw new CliArgumentException("Unreal package has multiple matching binaries. Specify --build shipping|development or --platform to select one.")
        };
    }
}
