using System.IO.Pipes;
using System.Text;

namespace UeDtLauncher;

internal sealed class RuntimeStderr : IDisposable
{
    private const int Capacity = 16 * 1024;
    private readonly AnonymousPipeServerStream _pipe = new(PipeDirection.In, HandleInheritability.Inheritable);
    private readonly byte[] _tail = new byte[Capacity];
    private int _length;
    private bool _truncated;
    private Task? _drain;

    internal IntPtr Writer => _pipe.ClientSafePipeHandle.DangerousGetHandle();

    internal void StartDrain()
    {
        _pipe.DisposeLocalCopyOfClientHandle();
        _drain = Task.Factory.StartNew(Drain, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    private void Drain()
    {
        var buffer = new byte[4096];
        try
        {
            int count;
            while ((count = _pipe.Read(buffer)) > 0)
            {
                var discard = Math.Max(0, _length + count - Capacity);
                if (discard > 0)
                {
                    _truncated = true;
                    Buffer.BlockCopy(_tail, discard, _tail, 0, _length - discard);
                    _length -= discard;
                }
                Buffer.BlockCopy(buffer, 0, _tail, _length, count);
                _length += count;
            }
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException) { }
    }

    internal string Tail()
    {
        // An unrelated process may have received a copy of stderr. Never hold up the
        // launch result or runtime completion waiting for that process to close it.
        if (_drain is null || !_drain.Wait(TimeSpan.FromMilliseconds(500))) return "";
        var start = _truncated ? Array.IndexOf(_tail, (byte)'\n', 0, _length) + 1 : 0;
        if (_truncated && start == 0) return "";
        var text = Encoding.UTF8.GetString(_tail, start, _length - start);
        if (_truncated)
        {
            var incompleteKey = text.IndexOf("PRIVATE KEY-----", StringComparison.Ordinal);
            if (incompleteKey >= 0 && !text[..incompleteKey].Contains("-----BEGIN ", StringComparison.Ordinal))
                text = text[(incompleteKey + "PRIVATE KEY-----".Length)..];
        }
        return new string(text.Where(character => !char.IsControl(character) || character is '\r' or '\n' or '\t').ToArray());
    }

    public void Dispose() => _pipe.Dispose();
}

internal static class RuntimeAttemptLog
{
    internal static string? Write(string attempt, string result, string stderr)
    {
        try
        {
            if (!Guid.TryParseExact(attempt, "N", out _)) return null;
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
                Environment.SpecialFolderOption.DoNotVerify);
            if (!Path.IsPathFullyQualified(local)) return null;
            var directory = LauncherSlotPaths.WritableTree(Path.Combine(local, "UE-DT Launcher", "RuntimeAttempts"));
            var path = Path.Combine(directory, attempt + ".log");
            ProtectedCredentialFile.CheckAncestors(directory);
            var safeTail = DiagnosticRedactor.Redact(stderr);
            // Escape newlines and terminal controls in payload text so it cannot forge log entries.
            var bytes = Encoding.UTF8.GetBytes($"{FileLogger.Timestamp(DateTimeOffset.UtcNow)} attempt={attempt} {result}\n" +
                "stderr=" + System.Text.Json.JsonSerializer.Serialize(safeTail, new System.Text.Json.JsonSerializerOptions
                {
                    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
                }) + "\n");
            if (OperatingSystem.IsWindows())
            {
                WindowsPortableStorage.EnsurePrivateDirectory(directory);
                using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                stream.Write(bytes);
            }
            else if (OperatingSystem.IsLinux())
            {
                Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                ProtectedCredentialFile.Write(path, bytes, managed: false, replace: false);
            }
            else return null;
            return path;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException)
        {
            return null;
        }
    }
}

internal sealed class RuntimeLaunchFailedException(string reason, string attempt, int? exitCode, int? signal,
    string? logPath, int? nativeError = null) : InvalidOperationException(reason switch
    {
        "exited" => "프로그램이 시작 직후 종료되었습니다.",
        "observation-missed" => "확인이 늦어 프로그램이 언제 종료됐는지 확인하지 못했습니다.",
        "spawn" when OperatingSystem.IsLinux() && nativeError == 13 => "프로그램을 시작할 수 없습니다. 실행 권한과 마운트 설정을 확인하세요.",
        "spawn" when OperatingSystem.IsLinux() && nativeError is 2 or 8 => "프로그램을 시작할 수 없습니다. 실행 파일 형식과 스크립트의 인터프리터 경로를 확인하세요.",
        _ => "프로그램을 시작할 수 없습니다."
    })
{
    internal string AttemptId => attempt;

    internal string FormatResult() =>
        $"FAIL {FileLogger.Timestamp(DateTimeOffset.UtcNow)} {Message} attempt={attempt} " +
        $"exit={exitCode?.ToString() ?? "-"} signal={signal?.ToString() ?? "-"} " +
        $"nativeError={nativeError?.ToString() ?? "-"} log={logPath ?? "-"}";
}
