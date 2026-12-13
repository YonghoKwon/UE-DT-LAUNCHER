namespace UeDtLauncher;

public static class SafePath
{
    internal static StringComparison FileSystemComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    internal static StringComparer FileSystemComparer =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public static string ResolveInside(string root, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            throw new InvalidOperationException("Manifest file path is empty.");
        }

        var normalizedRelative = relativePath.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
        if (Path.IsPathRooted(normalizedRelative))
        {
            throw new InvalidOperationException($"Manifest path must be relative: {relativePath}");
        }

        var fullRoot = Path.GetFullPath(root);
        var fullPath = Path.GetFullPath(Path.Combine(fullRoot, normalizedRelative));

        if (!IsInside(fullRoot, fullPath, FileSystemComparison))
        {
            throw new InvalidOperationException($"Manifest path escapes install directory: {relativePath}");
        }

        return fullPath;
    }

    /// <summary>
    /// Resolves like <see cref="ResolveInside"/> and additionally rejects paths that pass through a
    /// symlink/reparse point below the root, so writes cannot be redirected outside the install tree.
    /// Use at apply/extract time; plain <see cref="ResolveInside"/> is enough for validation-only checks.
    /// </summary>
    public static string ResolveInsideChecked(string root, string relativePath)
    {
        var fullPath = ResolveInside(root, relativePath);
        EnsureNoReparsePoints(Path.GetFullPath(root), fullPath);
        return fullPath;
    }

    public static void EnsureNoReparsePoints(string fullRoot, string fullPath)
    {
        // The root itself may legitimately be a symlink (e.g. a relocated install dir);
        // only components strictly below the root are rejected.
        var comparison = FileSystemComparison;
        var current = fullPath;
        while (!string.IsNullOrEmpty(current)
               && !string.Equals(current, fullRoot, comparison)
               && current.Length > fullRoot.Length)
        {
            if (IsReparsePoint(current))
                throw new InvalidOperationException($"Refusing to write through a symlink inside the install directory: {current}");

            current = Path.GetDirectoryName(current);
        }
    }

    internal static bool IsReparsePoint(string path)
    {
        var item = new FileInfo(path);
        var attributes = item.Attributes;
        return attributes == (FileAttributes)(-1)
            ? item.LinkTarget is not null
            : attributes.HasFlag(FileAttributes.ReparsePoint);
    }

    internal static bool IsInside(string fullRoot, string fullPath, StringComparison comparison)
    {
        var rootWithSeparator = fullRoot.EndsWith(Path.DirectorySeparatorChar)
            ? fullRoot
            : fullRoot + Path.DirectorySeparatorChar;
        return fullPath.StartsWith(rootWithSeparator, comparison)
               || string.Equals(fullPath, fullRoot, comparison);
    }

    /// <summary>
    /// Converts a Windows absolute path to extended-length form (<c>\\?\</c> or <c>\\?\UNC\</c>)
    /// immediately before Win32 P/Invoke calls so paths longer than 260 characters work even when
    /// LongPathsEnabled and longPathAware are not active. Do not use for comparison, logging, or display.
    /// </summary>
    internal static string ToWindowsExtendedPath(string path)
    {
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal))
            return path;
        var full = Path.GetFullPath(path);
        if (full.StartsWith(@"\\", StringComparison.Ordinal))
            return @"\\?\UNC\" + full[2..];
        return @"\\?\" + full;
    }
}
