using Microsoft.Win32.SafeHandles;

namespace UeDtLauncher;

internal static class OperatorTerminalLog
{
    internal static bool Enabled =>
        OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("UEDT_OPERATOR_TTY_LOG") == "1";

    internal static void WriteFailure(string reason)
    {
        if (!Enabled) return;

        try
        {
            // The interactive wrapper opens the private log on fd 9 itself.
            // No log path is taken from the environment or reopened by name.
            using var descriptor = new SafeFileHandle(new IntPtr(9), ownsHandle: false);
            using var stream = new FileStream(descriptor, FileAccess.Write);
            if (!stream.CanSeek) return;
            using var writer = new StreamWriter(stream);
            writer.WriteLine(reason);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // The wrapper can still show the real exit code if the log is unavailable.
        }
    }
}
