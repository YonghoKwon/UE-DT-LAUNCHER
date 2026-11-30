using System.ComponentModel;
using System.Runtime.InteropServices;

namespace UeDtLauncher.Distribution;

public sealed class DiskWarningSettings
{
    public decimal WarnUsedPercent { get; set; } = 80;
    public decimal CriticalUsedPercent { get; set; } = 90;
    public decimal WarnFreeZipMultiplier { get; set; } = 3;
    public decimal CriticalFreeZipMultiplier { get; set; } = 1.5m;
}

public sealed record DiskCapacity(long TotalBytes, long FreeBytes, long UsedBytes, decimal UsedPercent,
    long LargestZipBytes, string Status, IReadOnlyList<string> Reasons)
{
    internal static DiskCapacity Read(string root, long largestZip, DiskWarningSettings settings)
    {
        // Query the volume that actually contains the store, including nested mounts.
        ulong total, free, available;
        if (OperatingSystem.IsLinux() && IntPtr.Size == 8)
        {
            if (StatVfs(root, out var stat) != 0) throw VolumeError();
            total = checked(stat.Blocks * stat.FragmentSize);
            free = checked(stat.FreeBlocks * stat.FragmentSize);
            available = checked(stat.AvailableBlocks * stat.FragmentSize);
        }
        else if (OperatingSystem.IsWindows())
        {
            if (!GetDiskFreeSpaceEx(root, out available, out total, out _)) throw VolumeError();
            // These are the two caller-relative counts, even when a quota is enabled.
            free = available;
        }
        else throw new PlatformNotSupportedException("Distribution disk usage requires Windows or 64-bit Linux.");
        return Evaluate(checked((long)total), checked((long)free), checked((long)available), largestZip, settings);
    }

    public static DiskCapacity Evaluate(long total, long free, long available, long largestZip, DiskWarningSettings settings)
    {
        if (settings is null || settings.WarnUsedPercent < 0 || settings.WarnUsedPercent >= settings.CriticalUsedPercent ||
            settings.CriticalUsedPercent > 100 || settings.CriticalFreeZipMultiplier <= 0 ||
            settings.CriticalFreeZipMultiplier >= settings.WarnFreeZipMultiplier || settings.WarnFreeZipMultiplier > int.MaxValue)
            throw new InvalidDataException("Invalid diskWarning thresholds. Use increasing used percentages and decreasing positive free ZIP multipliers.");
        if (total <= 0 || free < 0 || free > total || available < 0 || available > free || largestZip < 0)
            throw new IOException("Invalid filesystem capacity or release ZIP size.");

        var used = total - free;
        var usedHundred = (decimal)used * 100;
        var criticalUsed = usedHundred >= total * settings.CriticalUsedPercent;
        var criticalFree = largestZip > 0 && available < largestZip * settings.CriticalFreeZipMultiplier;
        var warnUsed = usedHundred >= total * settings.WarnUsedPercent;
        var warnFree = largestZip > 0 && available < largestZip * settings.WarnFreeZipMultiplier;
        var reasons = new List<string>();
        if (warnUsed) reasons.Add(criticalUsed ? "used-percent-critical" : "used-percent-warning");
        if (warnFree) reasons.Add(criticalFree ? "free-below-critical-zip-multiple" : "free-below-warning-zip-multiple");
        var status = criticalUsed || criticalFree ? "critical" : reasons.Count != 0 ? "warn" : "ok";
        return new(total, available, used, usedHundred / total, largestZip, status, reasons);
    }

    private static IOException VolumeError() => new("Cannot read the filesystem capacity.", new Win32Exception(Marshal.GetLastPInvokeError()));

    // Linux 64-bit statvfs. The fields following f_bavail are not used.
    [StructLayout(LayoutKind.Explicit, Size = 112)]
    private struct LinuxVolume
    {
        [FieldOffset(8)] public ulong FragmentSize;
        [FieldOffset(16)] public ulong Blocks;
        [FieldOffset(24)] public ulong FreeBlocks;
        [FieldOffset(32)] public ulong AvailableBlocks;
    }

    [DllImport("libc", EntryPoint = "statvfs", SetLastError = true)]
    private static extern int StatVfs(string path, out LinuxVolume result);

    [DllImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceExW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpaceEx(string path, out ulong available, out ulong total, out ulong free);
}
