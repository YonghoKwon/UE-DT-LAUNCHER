using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;

namespace UeDtLauncher;

public static class PackageExtractor
{
    public static Task ExtractAsync(string archivePath, string destinationDir, string? format, Action<string>? log = null,
        CancellationToken cancellationToken = default) =>
        ExtractAsync(archivePath, destinationDir, format, null, new ZipIntakeLimits(), log, cancellationToken);

    internal static async Task ExtractAsync(string archivePath, string destinationDir, string? format, string? sevenZipPath,
        ZipIntakeLimits limits, Action<string>? log, CancellationToken cancellationToken)
    {
        LauncherSlotPaths.CheckWriteTree(destinationDir);
        destinationDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destinationDir));
        archivePath = Path.GetFullPath(archivePath);
        SafePath.EnsureNoReparsePoints(Path.GetPathRoot(destinationDir)!, destinationDir);
        if (new FileInfo(archivePath).Length > limits.MaxZipBytes)
            throw new InvalidDataException("Package archive exceeds its size limit.");

        var normalizedFormat = (format ?? Path.GetExtension(archivePath).TrimStart('.')).ToLowerInvariant();
        if (normalizedFormat == "zip")
        {
            log?.Invoke($"Extracting ZIP: {archivePath}");
            await ExtractZipAsync(archivePath, destinationDir, limits, cancellationToken);
        }
        else if (normalizedFormat is "7z" or "7zip")
        {
            var tool = Find7ZipTool(sevenZipPath);
            log?.Invoke($"Extracting 7z: {archivePath}");
            await ExtractWith7ZipAsync(tool, archivePath, destinationDir, limits, cancellationToken);
        }
        else
        {
            throw new NotSupportedException($"Unsupported package format: {normalizedFormat}");
        }
    }

    private static async Task ExtractZipAsync(string archivePath, string destinationDir, ZipIntakeLimits limits,
        CancellationToken token)
    {
        using var archive = ZipFile.OpenRead(archivePath);
        if (archive.Entries.Count > limits.MaxFiles) throw new InvalidDataException("ZIP entry limit exceeded.");

        var paths = new PackagePathTree(SafePath.FileSystemComparer, rejectDirectoryAliases: true);
        var explicitPaths = new HashSet<string>(SafePath.FileSystemComparer);
        var targets = new List<(ZipArchiveEntry Entry, string Target, bool Directory)>(archive.Entries.Count);
        long remaining = limits.MaxExpandedBytes;
        foreach (var entry in archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            _ = SafePath.ResolveInside(destinationDir, entry.FullName);
            var item = PackagePathTree.Inspect(entry, rejectReparsePoints: true);
            AddArchivePath(paths, explicitPaths, item.Path, item.Directory);
            var target = SafePath.ResolveInsideChecked(destinationDir, item.Path);
            targets.Add((entry, target, item.Directory));
            ConsumeBudget(ref remaining, entry.Length);
        }

        Directory.CreateDirectory(destinationDir);
        var buffer = new byte[128 * 1024];
        foreach (var (entry, target, directory) in targets)
        {
            token.ThrowIfCancellationRequested();
            SafePath.EnsureNoReparsePoints(destinationDir, target);
            if (directory)
            {
                Directory.CreateDirectory(target);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await using var input = entry.Open();
            await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, buffer.Length, FileOptions.Asynchronous);
            var entryRemaining = entry.Length;
            int count;
            while ((count = await input.ReadAsync(buffer, token)) > 0)
            {
                ConsumeBudget(ref entryRemaining, count);
                await output.WriteAsync(buffer.AsMemory(0, count), token);
            }
            if (entryRemaining != 0) throw new InvalidDataException("Truncated ZIP entry.");
        }
    }

    private static void AddArchivePath(PackagePathTree tree, HashSet<string> explicitPaths, string path, bool directory)
    {
        tree.Add(path, directory);
        if (!explicitPaths.Add(path)) throw new InvalidDataException("Duplicate package entry.");
    }

    private static void ConsumeBudget(ref long remaining, long size)
    {
        if (size < 0 || size > remaining) throw new InvalidDataException("Expanded archive size limit exceeded.");
        remaining -= size;
    }

    private static async Task ExtractWith7ZipAsync(string tool, string archivePath, string destinationDir,
        ZipIntakeLimits limits, CancellationToken token)
    {
        var expectedFiles = new Dictionary<string, long>(StringComparer.Ordinal);
        var expectedTree = new PackagePathTree(SafePath.FileSystemComparer, rejectDirectoryAliases: true);
        await Run7ZipAsync(tool, ["l", "-slt", "-ba", "-sccUTF-8", "-t7z", "--", archivePath],
            output => Read7ZipListingAsync(output, expectedTree, expectedFiles, limits, token), token);

        var tempDir = destinationDir + ".extract-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(tempDir);
        try
        {
            await Run7ZipAsync(tool, ["x", "-y", "-bso0", "-bsp0", "-t7z", "-o" + tempDir, "--", archivePath],
                output => output.BaseStream.CopyToAsync(Stream.Null, token), token);
            MoveExtractedTree(tempDir, destinationDir, expectedTree, expectedFiles, limits, token);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    internal static async Task Read7ZipListingAsync(TextReader output, PackagePathTree paths, Dictionary<string, long> files,
        ZipIntakeLimits limits, CancellationToken token)
    {
        var explicitPaths = new HashSet<string>(SafePath.FileSystemComparer);
        var record = new Dictionary<string, string>(StringComparer.Ordinal);
        long remaining = limits.MaxExpandedBytes;
        long listingCharacters = 128 * 1024 * 1024;
        while (await output.ReadLineAsync(token) is { } line)
        {
            ConsumeBudget(ref listingCharacters, line.Length + 1L);
            if (line.Length == 0)
            {
                ReadRecord();
                continue;
            }

            var separator = line.IndexOf(" = ", StringComparison.Ordinal);
            if (separator <= 0 || !record.TryAdd(line[..separator], line[(separator + 3)..]) ||
                record.Count > 32 || line.Length > 8192)
                throw new InvalidDataException("Invalid 7z listing.");
        }
        ReadRecord();

        void ReadRecord()
        {
            if (record.Count == 0) return;
            if (explicitPaths.Count >= limits.MaxFiles || record.ContainsKey("Symbolic Link") ||
                record.ContainsKey("Hard Link") || record.ContainsKey("Alternate Stream") ||
                !record.TryGetValue("Path", out var name) ||
                !record.TryGetValue("Size", out var sizeText) ||
                !long.TryParse(sizeText, NumberStyles.None, CultureInfo.InvariantCulture, out var size))
                throw new InvalidDataException("Unsupported 7z entry or entry limit exceeded.");

            var attributes = record.GetValueOrDefault("Attributes", "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var windows = attributes.FirstOrDefault()?.Split('_')[0] ?? "";
            var unix = attributes.FirstOrDefault(value => value.Length == 10);
            var directory = record.GetValueOrDefault("Folder") == "+" || windows.Contains('D') || unix?.StartsWith('d') == true;
            if (windows.Contains('L') || unix is not null && unix[0] != (directory ? 'd' : '-') || directory && size != 0)
                throw new InvalidDataException("Links, special entries and nonempty directory records are not allowed.");

            var path = ReleaseSidecar.Relative(name);
            AddArchivePath(paths, explicitPaths, path, directory);
            ConsumeBudget(ref remaining, size);
            if (!directory) files.Add(path, size);
            record.Clear();
        }
    }

    private static void MoveExtractedTree(string tempDir, string destinationDir, PackagePathTree expectedTree,
        Dictionary<string, long> expectedFiles, ZipIntakeLimits limits, CancellationToken token)
    {
        if (SafePath.IsReparsePoint(tempDir)) throw new InvalidDataException("The 7z output root is a link.");
        var targets = new List<(FileSystemInfo Source, string Target)>();
        var directories = new Queue<DirectoryInfo>();
        directories.Enqueue(new DirectoryInfo(tempDir));
        long remaining = limits.MaxExpandedBytes;
        while (directories.TryDequeue(out var directory))
        {
            foreach (var item in directory.EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested();
                if (SafePath.IsReparsePoint(item.FullName))
                    throw new InvalidDataException("The 7z output contains a link.");
                var relative = ReleaseSidecar.Relative(Path.GetRelativePath(tempDir, item.FullName));
                if (expectedTree.Find(relative) is not { } entry || entry.Path != relative || entry.Directory != (item is DirectoryInfo))
                    throw new InvalidDataException("The 7z output contains an undeclared entry.");
                var target = SafePath.ResolveInsideChecked(destinationDir, relative);
                if (item is DirectoryInfo child)
                {
                    directories.Enqueue(child);
                }
                else
                {
                    var length = ((FileInfo)item).Length;
                    ConsumeBudget(ref remaining, length);
                    if (!expectedFiles.Remove(relative, out var declared) || length != declared)
                        throw new InvalidDataException("The 7z output does not match the declared files.");
                }
                targets.Add((item, target));
            }
        }
        if (expectedFiles.Count != 0) throw new InvalidDataException("The 7z output is incomplete.");

        Directory.CreateDirectory(destinationDir);
        foreach (var (item, target) in targets)
        {
            token.ThrowIfCancellationRequested();
            SafePath.EnsureNoReparsePoints(destinationDir, target);
            if (item is DirectoryInfo) Directory.CreateDirectory(target);
            else File.Move(item.FullName, target);
        }
    }

    private static async Task Run7ZipAsync(string tool, string[] arguments, Func<StreamReader, Task> readOutput,
        CancellationToken token)
    {
        var startInfo = new ProcessStartInfo(tool)
        {
            WorkingDirectory = Path.GetDirectoryName(tool)!,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8
        };
        LauncherSlotPaths.SnapshotChildEnvironment(startInfo);
        foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);

        token.ThrowIfCancellationRequested();
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start 7z.");
        var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, token);
        try
        {
            await readOutput(process.StandardOutput);
            await process.WaitForExitAsync(token);
            await errors;
            if (process.ExitCode != 0) throw new InvalidDataException($"7z failed with exit code {process.ExitCode}.");
        }
        finally
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) when (process.HasExited) { }
            await process.WaitForExitAsync(CancellationToken.None);
        }
    }

    internal static string Find7ZipTool(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new NotSupportedException("7z package extraction requires security.sevenZipExecutablePath.");
        if (!Path.IsPathFullyQualified(path))
            throw new InvalidOperationException("The configured 7z executable path must be absolute.");
        var fullPath = Path.GetFullPath(path);
        var names = OperatingSystem.IsWindows() ? new[] { "7z.exe", "7zz.exe", "7za.exe" } : new[] { "7z", "7zz", "7za" };
        if (!names.Contains(Path.GetFileName(fullPath), SafePath.FileSystemComparer) || !File.Exists(fullPath))
            throw new InvalidOperationException("The configured 7z executable is unavailable or unsupported.");
        SafePath.EnsureNoReparsePoints(Path.GetPathRoot(fullPath)!, fullPath);
        return fullPath;
    }
}
