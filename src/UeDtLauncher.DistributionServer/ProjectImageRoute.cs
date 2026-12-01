namespace UeDtLauncher.Distribution;

internal sealed record ProjectImageRoute(string Project, string FileName)
{
    internal const string Prefix = "/releases/_project-assets";

    internal static ProjectImageRoute? Parse(string path)
    {
        if (!path.StartsWith(Prefix + "/", StringComparison.Ordinal)) return null;
        var segments = path[(Prefix.Length + 1)..].Split('/');
        if (segments.Length != 2 || !ProjectImage.IsFileName(segments[1])) return null;
        try { ReleaseSidecar.Segment(segments[0]); }
        catch (InvalidDataException) { return null; }
        return new(segments[0], segments[1]);
    }
}
