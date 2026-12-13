using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace UeDtLauncher;

// A read lease is granted by the kernel only when no writable handle exists.
// It covers processes whose descriptors are invisible through /proc.
internal sealed class LogCleanupLinuxLease : IDisposable
{
    private const int SigIo = 29, Block = 0, SetMask = 2;
    private const int SetOwnerEx = 15, SetLease = 1024, GetLease = 1025, ReadLock = 0, WriteLock = 1, Unlock = 2;
    private SignalSet _io;
    private readonly SignalSet _previous;

    internal LogCleanupLinuxLease()
    {
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64) throw new PlatformNotSupportedException();
        if (sigemptyset(ref _io) != 0 || sigaddset(ref _io, SigIo) != 0) throw NativeError();
        var error = pthread_sigmask(Block, ref _io, out _previous);
        if (error != 0) throw new IOException("Cannot block lease notifications.", new Win32Exception(error));
    }

    internal void Acquire(SafeFileHandle file, bool heldWritable = false)
    {
        // F_OWNER_TID directs the notification to this synchronous cleanup thread only.
        const long gettid = 186;
        var owner = new LeaseOwner(0, checked((int)syscall(gettid)));
        if (owner.Id <= 0 || fcntl(file, SetOwnerEx, ref owner) != 0 ||
            fcntl(file, SetLease, heldWritable ? WriteLock : ReadLock) != 0)
            throw NativeError();
    }

    internal static void Release(SafeFileHandle file)
    {
        if (fcntl(file, SetLease, Unlock) != 0) throw NativeError();
    }

    internal static bool Held(SafeFileHandle file) => fcntl(file, GetLease, 0) == ReadLock;

    public void Dispose()
    {
        // Release all leased handles before restoring the thread mask. Consume any
        // break notification queued for this thread since the last check.
        var timeout = new Timespec();
        while (sigtimedwait(ref _io, IntPtr.Zero, ref timeout) == SigIo) { }
        var previous = _previous;
        _ = pthread_sigmask(SetMask, ref previous, out _);
    }

    private static IOException NativeError() => new("Cannot establish that a log has no writer.",
        new Win32Exception(Marshal.GetLastPInvokeError()));

    [StructLayout(LayoutKind.Sequential, Size = 128)] private struct SignalSet;
    [StructLayout(LayoutKind.Sequential)] private readonly record struct LeaseOwner(int Type, int Id);
    [StructLayout(LayoutKind.Sequential)] private struct Timespec { internal long Seconds, Nanoseconds; }

    [DllImport("libc", SetLastError = true)] private static extern int sigemptyset(ref SignalSet set);
    [DllImport("libc", SetLastError = true)] private static extern int sigaddset(ref SignalSet set, int signal);
    [DllImport("libpthread.so.0")] private static extern int pthread_sigmask(int how, ref SignalSet set, out SignalSet previous);
    [DllImport("libc", SetLastError = true)] private static extern int sigtimedwait(ref SignalSet set, IntPtr info, ref Timespec timeout);
    [DllImport("libc", SetLastError = true)] private static extern int fcntl(SafeFileHandle file, int operation, ref LeaseOwner owner);
    [DllImport("libc", SetLastError = true)] private static extern int fcntl(SafeFileHandle file, int operation, int value);
    [DllImport("libc", SetLastError = true)] private static extern long syscall(long number);
}
