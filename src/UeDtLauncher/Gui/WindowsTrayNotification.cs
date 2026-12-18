using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace UeDtLauncher.Gui;

internal static class WindowsTrayNotification
{
    private static readonly Guid UserNotificationClass = new("0010890e-8789-413c-adbc-48f5b511b3af");

    internal static void TryShow(string project, bool completed, bool canLaunch, Action<string> recordFailure)
        => TryShowMessage(Message(project, completed, canLaunch), completed, recordFailure);

    internal static void TryShowLauncherFailure(string message, Action<string> recordFailure, Action open)
        => TryShowMessage(message, false, recordFailure, open);

    internal static void TryShowLauncherUpdate(string message, Action<string> recordFailure, Action open)
        => TryShowMessage(message, true, recordFailure, open);

    private static void TryShowMessage(string message, bool completed, Action<string> recordFailure, Action? open = null)
    {
        RunGuarded(() =>
        {
            if (!OperatingSystem.IsWindows()) return;
            // Shell Show can wait until dismissal. Keep it off both the UI thread and the thread pool.
            var worker = new Thread(() => RunGuarded(() =>
            {
                if (OperatingSystem.IsWindows()) Show(message, completed, open);
            }, recordFailure)) { IsBackground = true };
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
        }, recordFailure);
    }

    internal static void RunGuarded(Action display, Action<string> recordFailure)
    {
        try { display(); }
        catch (Exception error) when (IsNonFatal(error))
        {
            try
            {
                recordFailure($"Windows 알림 표시 실패 ({error.GetType().Name}, 0x{error.HResult:X8}).");
            }
            catch (Exception loggingError) when (IsNonFatal(loggingError)) { }
        }
    }

    private static bool IsNonFatal(Exception error) =>
        error is not (OutOfMemoryException or StackOverflowException or AccessViolationException);

    internal static string Message(string project, bool completed, bool canLaunch) => !completed
        ? $"{project} · 설치 실패. 런처에서 상태 확인"
        : canLaunch ? $"{project} · 설치 완료. 런처에서 실행" : $"{project} · 설치 완료";

    [SupportedOSPlatform("windows")]
    private static void Show(string message, bool completed, Action? open)
    {
        const uint noSound = 0x10;
        const uint respectQuietTime = 0x80;
        object? instance = null;
        try
        {
            var type = Type.GetTypeFromCLSID(UserNotificationClass);
            if (type is null) return;
            instance = Activator.CreateInstance(type);
            if (instance is not IUserNotification2 notification) return;
            const string title = "DT Launcher";
            notification.SetIconInfo(IntPtr.Zero, title);
            notification.SetBalloonInfo(title, message, (completed ? 1u : 2u) | noSound | respectQuietTime);
            notification.SetBalloonRetry(5000, 0, 0);
            notification.Show(IntPtr.Zero, 1000, open is null ? null : new NotificationCallback(open));
        }
        finally
        {
            if (instance is not null && Marshal.IsComObject(instance)) Marshal.FinalReleaseComObject(instance);
        }
    }

    [ComImport, Guid("215913CC-57EB-4FAB-AB5A-E5FA7BEA2A6C"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUserNotification2
    {
        void SetBalloonInfo([MarshalAs(UnmanagedType.LPWStr)] string title, [MarshalAs(UnmanagedType.LPWStr)] string text, uint flags);
        void SetBalloonRetry(uint showTime, uint interval, uint retryCount);
        void SetIconInfo(IntPtr icon, [MarshalAs(UnmanagedType.LPWStr)] string tooltip);
        void Show(IntPtr queryContinue, uint pollInterval,
            [MarshalAs(UnmanagedType.Interface)] ILauncherTrayNotificationCallback? callback);
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class NotificationCallback(Action open) : ILauncherTrayNotificationCallback
    {
        public void OnBalloonUserClick(IntPtr position) => open();
        public void OnLeftClick(IntPtr position) => open();
        public void OnContextMenu(IntPtr position) { }
    }
}

[ComVisible(true), Guid("19108294-0441-4AFF-8013-FA0A730B0BEA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface ILauncherTrayNotificationCallback
{
    void OnBalloonUserClick(IntPtr position);
    void OnLeftClick(IntPtr position);
    void OnContextMenu(IntPtr position);
}
