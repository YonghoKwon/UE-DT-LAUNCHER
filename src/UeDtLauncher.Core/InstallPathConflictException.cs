namespace UeDtLauncher;

internal sealed record ProtectedInstallPath(string Label, string? Path)
{
    internal static void Check(string candidate, bool previous, IEnumerable<ProtectedInstallPath> paths)
    {
        foreach (var item in paths)
        {
            if (item.Path is null) continue;
            var path = System.IO.Path.GetFullPath(item.Path);
            if (SafePath.IsInside(candidate, path, SafePath.FileSystemComparison) ||
                SafePath.IsInside(path, candidate, SafePath.FileSystemComparison))
                throw new InstallPathConflictException(item.Label, candidate, path, previous);
        }
    }
}

internal sealed class InstallPathConflictException(string label, string candidate, string protectedPath, bool previous,
    string guidance = "다른 폴더를 선택해 주세요.", string? displayPath = null)
    : IOException($"{FormatCause(label, previous, displayPath)} {guidance}")
{
    internal string Label { get; } = label;
    internal string Candidate { get; } = candidate;
    internal string ProtectedPath { get; } = protectedPath;
    internal bool Previous { get; } = previous;
    internal string Cause { get; } = FormatCause(label, previous, displayPath);
    internal string NextAction { get; } = guidance;

    private static string FormatCause(string label, bool previous, string? displayPath) =>
        $"{(previous ? "직전 보관 폴더(.previous)" : "선택한 폴더")}가 {label} 항목과 겹칩니다." +
        (displayPath is null ? "" : $" 확인할 폴더는 '{displayPath}'입니다.");
}
