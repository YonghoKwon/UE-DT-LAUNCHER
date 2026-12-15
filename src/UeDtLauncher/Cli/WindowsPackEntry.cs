using System.Text;

namespace UeDtLauncher;

internal static class WindowsPackEntry
{
    internal const string FileName = "패키지 만들기.cmd";

    internal static void TryInstall(string bootstrap)
    {
        if (!File.Exists(Path.Combine(bootstrap, "UeDtLauncher.exe")) &&
            !File.Exists(Path.Combine(bootstrap, "UeDtLauncher.Developer.exe"))) return;
        try
        {
            var target = SafePath.ResolveInsideChecked(bootstrap, FileName);
            if (File.Exists(target) || Directory.Exists(target)) return;
            LauncherSlotPaths.CheckWrite(target);
            using var resource = typeof(WindowsPackEntry).Assembly.GetManifestResourceStream("UeDtLauncher.PackLauncher.cmd")!;
            using var reader = new StreamReader(resource, Encoding.ASCII);
            var bytes = Encoding.ASCII.GetBytes(reader.ReadToEnd().ReplaceLineEndings("\r\n"));
            var temp = Path.Combine(bootstrap, ".uedt-pack-" + Guid.NewGuid().ToString("N"));
            var ownsTemp = false;
            try
            {
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    ownsTemp = true;
                    file.Write(bytes);
                }
                File.Move(temp, target, overwrite: false);
                ownsTemp = false;
            }
            finally { if (ownsTemp) File.Delete(temp); }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // A managed or read-only launcher folder can still use pack through the EXE.
        }
    }
}
