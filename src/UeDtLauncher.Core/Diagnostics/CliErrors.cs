using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace UeDtLauncher;

/// <summary>Public CLI errors use allowlisted causes; exception messages remain in redacted crash reports.</summary>
public static class CliErrors
{
    /// <summary>Use UTF-8 on redirected streams without changing the OS console code page.</summary>
    public static void ConfigureRedirectedConsole()
    {
        ConfigureStream(error: true);
        ConfigureStream(error: false);
    }

    [SupportedOSPlatform("windows")]
    internal static TextWriter? ConfigureWindowsCliRedirectedConsole(bool quoteLines)
    {
        // A receiving process can choose UTF-8 for its own reader independently of the console.
        var utf8Requested = string.Equals(Environment.GetEnvironmentVariable("UE_DT_OUTPUT_ENCODING"), "utf-8",
            StringComparison.OrdinalIgnoreCase);
        var matchWindowsPowerShell = !quoteLines && !utf8Requested;
        ConfigureStream(error: true, quoteLines, matchWindowsPowerShell);
        return ConfigureStream(error: false, quoteLines, matchWindowsPowerShell);
    }

    [SupportedOSPlatform("windows")]
    internal static void ConfigureWindowsConsole()
    {
        var output = GetStdHandle(-11);
        var error = GetStdHandle(-12);
        if (GetConsoleMode(output, out _)) Console.SetOut(new UnicodeConsoleWriter(output));
        if (GetConsoleMode(error, out _)) Console.SetError(new UnicodeConsoleWriter(error));
    }

    private sealed class UnicodeConsoleWriter(IntPtr handle) : TextWriter
    {
        public override Encoding Encoding => Encoding.Unicode;
        public override void Write(char value) => Write(value.ToString());
        public override void WriteLine(string? value) => Write(value + NewLine);

        public override void Write(string? value)
        {
            if (string.IsNullOrEmpty(value)) return;
            var offset = 0;
            while (offset < value.Length)
            {
                var length = Math.Min(8192, value.Length - offset);
                if (offset + length < value.Length && char.IsHighSurrogate(value[offset + length - 1])) length--;
                var chunk = offset == 0 && length == value.Length ? value : value.Substring(offset, length);
                if (!WriteConsole(handle, chunk, (uint)length, out var written, IntPtr.Zero) || written == 0)
                    throw new IOException("Windows console output is unavailable.", Marshal.GetLastWin32Error());
                offset += (int)written;
            }
        }
    }

    // PowerShell 7 can decode native pipes with a legacy code page that cannot
    // represent Korean at all. JSON string escapes survive that decoding.
    private sealed class PowerShellWriter(TextWriter output) : TextWriter
    {
        private readonly StringBuilder _line = new();
        public override Encoding Encoding => output.Encoding;

        public override void Write(char value)
        {
            if (value == '\n') Publish();
            else _line.Append(value);
        }

        public override void Write(string? value)
        {
            if (value is null) return;
            foreach (var character in value) Write(character);
        }

        public override void WriteLine(string? value)
        {
            Write(value);
            Publish();
        }

        public override void Flush()
        {
            if (_line.Length > 0) Publish();
            output.Flush();
        }

        private void Publish()
        {
            if (_line.Length > 0 && _line[^1] == '\r') _line.Length--;
            output.WriteLine(System.Text.Json.JsonSerializer.Serialize(_line.ToString()));
            _line.Clear();
        }
    }

    private static TextWriter? ConfigureStream(bool error, bool quoteLines = false, bool matchWindowsPowerShell = false)
    {
        Encoding? shellEncoding = null;
        if (OperatingSystem.IsWindows())
        {
            // Do not initialize Console's cached redirection state while a WinExe has no console/standard handles yet.
            var handle = RedirectedStandardHandle(error ? -12 : -11);
            if (handle == IntPtr.Zero) return null;
            if (matchWindowsPowerShell) shellEncoding = WindowsPowerShellPipeEncoding(handle);
        }
        else if (!(error ? Console.IsErrorRedirected : Console.IsOutputRedirected)) return null;

        try
        {
            var stream = error ? Console.OpenStandardError() : Console.OpenStandardOutput();
            if (ReferenceEquals(stream, Stream.Null) || !stream.CanWrite) return null;
            var raw = TextWriter.Synchronized(new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true });
            var writer = quoteLines ? new PowerShellWriter(raw) :
                shellEncoding is not null ? new StreamWriter(stream, shellEncoding) { AutoFlush = true } : raw;
            if (error) Console.SetError(writer);
            else Console.SetOut(writer);
            return quoteLines || shellEncoding is not null ? raw : null;
        }
        catch (IOException) { /* Preserve Console's existing behavior for unavailable handles. */ }
        return null;
    }

    [SupportedOSPlatform("windows")]
    private static Encoding? WindowsPowerShellPipeEncoding(IntPtr handle)
    {
        // Windows PowerShell decodes native text with the attached console's output code page.
        // The matching writer is only for a pipe opened by Windows PowerShell itself.
        var codePage = GetConsoleOutputCP();
        if (codePage is 0 or 65001 || (GetFileType(handle) & 0x7fff) != 3 ||
            !GetNamedPipeServerProcessId(handle, out var reader) || reader == 0)
            return null;
        try
        {
            using var process = Process.GetProcessById((int)reader);
            return process.ProcessName.Equals("powershell", StringComparison.OrdinalIgnoreCase)
                ? CodePagesEncodingProvider.Instance.GetEncoding((int)codePage)
                : null;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return null;
        }
    }

    internal static IntPtr RedirectedStandardHandle(int id)
    {
        var handle = GetStdHandle(id);
        if (handle == IntPtr.Zero || handle == new IntPtr(-1)) return IntPtr.Zero;
        // Console/NUL character devices keep their native Console behavior; only real files and pipes get UTF-8 writers.
        return (GetFileType(handle) & 0x7fff) is 1 or 3 ? handle : IntPtr.Zero;
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GetStdHandle(int id);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint GetFileType(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern uint GetConsoleOutputCP();
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetNamedPipeServerProcessId(IntPtr pipe, out uint processId);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetConsoleMode(IntPtr handle, out uint mode);
    [DllImport("kernel32.dll", EntryPoint = "WriteConsoleW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool WriteConsole(IntPtr handle, string text, uint length, out uint written, IntPtr reserved);

    public static string Write(TextWriter output, Exception error, bool details = false, bool server = false, bool multiline = false)
    {
        var code = LauncherFailure.Code(error);
        var credentialAdvice = CredentialPathAdvice.From(error);
        var captured = !server && credentialAdvice is not null && OperatingSystem.IsLinux() &&
            Environment.GetEnvironmentVariable("UEDT_OPERATOR_PARENT") == "1";
        var guidance = LauncherGuidance.For(error, includeLocalPath: !server && !captured);
        if (captured && OperatingSystem.IsLinux()) WriteCredentialAdvice(LauncherGuidance.For(error, includeLocalPath: true));
        var supportId = (error as InstallPathLengthException)?.SupportId ?? Guid.NewGuid().ToString("N");
        var cause = guidance.Message;
        var next = guidance.NextAction;
        if (error is CliArgumentException)
        {
            cause = error.Message;
            if (multiline) next = "--help에서 명령 사용법과 필수 옵션을 확인한 뒤 다시 실행하세요.";
        }
        if (server)
        {
            (cause, next) = error switch
            {
                FileNotFoundException or DirectoryNotFoundException => ("설정 또는 대상 파일이 없습니다.", "--config와 선택한 작업의 입력 파일을 확인하세요."),
                UnauthorizedAccessException => ("작업 경로에 필요한 권한이 없습니다.", "관리자에게 소유자와 보호 ACL 확인을 요청하세요."),
                IOException => ("저장 작업을 완료할 수 없거나 다른 작업이 잠금을 보유합니다.", "serve/watch와 유지보수 작업 상태 및 저장 공간을 확인한 뒤 다시 조회하세요."),
                InvalidOperationException => ("대상 상태 또는 승격 revision이 현재 조건과 맞지 않습니다.", "대상과 현재 revision을 다시 조회한 뒤 새로 확인하세요."),
                ArgumentException or System.Text.Json.JsonException => ("명령 입력 또는 설정 형식이 올바르지 않습니다.", "--help와 설정 파일의 필수 항목을 확인하세요."),
                _ => (cause, next)
            };
        }
        var type = server ? error.GetType().Name + ": " : string.Empty;
        OperatorTerminalLog.WriteFailure(credentialAdvice?.Message ?? cause);
        if (multiline)
        {
            output.WriteLine($"ERROR [{code}] {type}{cause}");
            output.WriteLine($"다음 조치: {next}");
            output.WriteLine($"지원 ID: {supportId}");
        }
        else output.WriteLine($"ERROR [{code}] {type}{cause} 다음 조치: {next} 지원 ID: {supportId}");
        if (details)
        {
            var types = new List<string>();
            for (Exception? current = error; current is not null && types.Count < 16; current = current.InnerException)
                types.Add(current.GetType().Name);
            output.WriteLine("Details: " + DiagnosticRedactor.Redact(string.Join(" -> ", types)));
        }
        return supportId;
    }

    [SupportedOSPlatform("linux")]
    private static void WriteCredentialAdvice(LauncherGuidance guidance)
    {
        try
        {
            using var stream = int.TryParse(Environment.GetEnvironmentVariable("UEDT_CREDENTIAL_ADVICE_FD"), out var fd) && fd > 2
                ? new FileStream(new SafeFileHandle((IntPtr)fd, ownsHandle: false), FileAccess.Write)
                : !Console.IsInputRedirected
                    ? new FileStream("/proc/self/fd/0", FileMode.Open, FileAccess.Write) : null;
            if (stream is null) return;
            using var display = new StreamWriter(stream);
            display.WriteLine(guidance.Message);
            display.WriteLine(guidance.NextAction);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { }
    }
}
