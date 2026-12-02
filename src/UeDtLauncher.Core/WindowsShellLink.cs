using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;
using System.Text;

namespace UeDtLauncher;

[SupportedOSPlatform("windows")]
internal sealed class WindowsShellLink : IDisposable
{
    private const int MaxPath = 260;
    private const uint RawTarget = 4;
    private readonly object _instance = new ShellLink();
    private readonly IShellLinkW _link;
    private readonly IPersistFile _file;

    internal WindowsShellLink(string? path = null)
    {
        try
        {
            _link = (IShellLinkW)_instance;
            _file = (IPersistFile)_instance;
            if (path is not null) _file.Load(path, 0);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal string TargetPath
    {
        get
        {
            var value = new StringBuilder(MaxPath);
            _link.GetPath(value, value.Capacity, IntPtr.Zero, RawTarget);
            return value.ToString();
        }
        set => _link.SetPath(value);
    }

    internal string Arguments
    {
        get
        {
            var value = new StringBuilder(32768);
            _link.GetArguments(value, value.Capacity);
            return value.ToString();
        }
        set => _link.SetArguments(value);
    }

    internal string Description
    {
        get
        {
            var value = new StringBuilder(MaxPath);
            _link.GetDescription(value, value.Capacity);
            return value.ToString();
        }
        set => _link.SetDescription(value);
    }

    internal string WorkingDirectory
    {
        get
        {
            var value = new StringBuilder(MaxPath);
            _link.GetWorkingDirectory(value, value.Capacity);
            return value.ToString();
        }
        set => _link.SetWorkingDirectory(value);
    }

    internal void Save(string path) => _file.Save(path, false);

    public void Dispose() => Marshal.FinalReleaseComObject(_instance);

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink;

    // IShellLinkW ABI order from shobjidl_core.h. Unicode applies to every string.
    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int capacity, IntPtr findData, uint flags);
        void GetIDList(out IntPtr list);
        void SetIDList(IntPtr list);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder description, int capacity);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string description);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder directory, int capacity);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string directory);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder arguments, int capacity);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string arguments);
        void GetHotkey(out ushort hotkey);
        void SetHotkey(ushort hotkey);
        void GetShowCmd(out int show);
        void SetShowCmd(int show);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder iconPath, int capacity, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string iconPath, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
        void Resolve(IntPtr window, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
    }
}
