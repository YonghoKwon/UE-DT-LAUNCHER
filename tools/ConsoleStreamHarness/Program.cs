using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using UeDtLauncher;

// Test-only executable. No reference from any product/publish/installer project.
if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
if (args[0] == "guard")
{
    var savedOut = Console.Out; var savedError = Console.Error;
    var output = Native.GetStdHandle(-11); var error = Native.GetStdHandle(-12);
    var handle = args[1] == "null" ? IntPtr.Zero : new IntPtr(-1);
    if (args[1] == "closed")
    {
        handle = Native.CreateFile("NUL", 0x40000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        Native.CloseHandle(handle);
    }
    object result;
    try
    {
        if (args[1] != "pipe") { Native.SetStdHandle(-11, handle); Native.SetStdHandle(-12, handle); }
        CliErrors.ConfigureRedirectedConsole();
        result = new { mode = args[1], outputWriterPreserved = ReferenceEquals(savedOut, Console.Out), errorWriterPreserved = ReferenceEquals(savedError, Console.Error) };
        if (args[1] == "pipe") { Console.WriteLine("한글 출력"); Console.Error.WriteLine("한글 오류"); }
    }
    finally
    {
        Native.SetStdHandle(-11, output); Native.SetStdHandle(-12, error);
        Console.SetOut(savedOut); Console.SetError(savedError);
    }
    File.WriteAllText(args[2], JsonSerializer.Serialize(result), new UTF8Encoding(false));
}
else if (args[0] == "console")
{
    var phase = "allocate-console";
    try
    {
        var result = Native.Capture(Path.GetFullPath(args[1]), args[2], args.Skip(4).ToArray(), ref phase);
        File.WriteAllText(args[3], JsonSerializer.Serialize(result), new UTF8Encoding(false));
    }
    catch (Exception error) when (error is Win32Exception or TimeoutException or IOException)
    {
        var diagnostic = new { phase, error = error.GetType().Name, nativeCode = (error as Win32Exception)?.NativeErrorCode,
            watchdog = error is TimeoutException ? error.Message : null };
        File.WriteAllText(args[3] + ".failure", JsonSerializer.Serialize(diagnostic), new UTF8Encoding(false));
        return 1;
    }
}
else if (args[0] == "headless") return Native.RunHeadless(args[1], args[2..]);
else throw new ArgumentException("Use guard, console or headless.");
return 0;

internal static class Native
{
    internal static int RunHeadless(string target, string[] arguments)
    {
        FreeConsole();
        var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>() };
        var command = new StringBuilder(Quote(target) + " " + string.Join(" ", arguments.Select(Quote)));
        if (!CreateProcess(target, command, IntPtr.Zero, IntPtr.Zero, false, 8, IntPtr.Zero,
            Path.GetDirectoryName(target), ref startup, out var process))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            if (WaitForSingleObject(process.Process, 30000) != 0)
                throw new TimeoutException("Headless launcher did not exit.");
            if (!GetExitCodeProcess(process.Process, out var exit))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            return (int)exit;
        }
        finally
        {
            if (WaitForSingleObject(process.Process, 0) != 0) TerminateProcess(process.Process, 99);
            CloseHandle(process.Thread);
            CloseHandle(process.Process);
        }
    }

    internal static object Capture(string target, string shell, string[] arguments, ref string phase)
    {
        // This child owns a private console. Its screen buffer is read directly, not redirected from the target.
        FreeConsole();
        if (!AllocConsole()) throw new Win32Exception(Marshal.GetLastWin32Error());
        var window = GetConsoleWindow();
        if (window != IntPtr.Zero) ShowWindow(window, 0);
        var buffer = CreateFile("CONOUT$", 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (buffer == new IntPtr(-1)) throw new Win32Exception(Marshal.GetLastWin32Error());
        var input = new IntPtr(-1);
        var job = IntPtr.Zero;
        ProcessInformation process = default;
        try
        {
            phase = "configure-console";
            input = CreateFile("CONIN$", 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (input == new IntPtr(-1) || !SetStdHandle(-10, input) || !SetStdHandle(-11, buffer) || !SetStdHandle(-12, buffer))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            if (!SetConsoleScreenBufferSize(buffer, new(220, 4000))) throw new Win32Exception(Marshal.GetLastWin32Error());
            phase = "configure-job";
            job = CreateJobObject(IntPtr.Zero, null);
            if (job == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            var limits = new ExtendedLimits(); limits.Basic.LimitFlags = 0x2000; // Kill only the children assigned to this owned test job on failure/close.
            if (!SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf<ExtendedLimits>())) throw new Win32Exception(Marshal.GetLastWin32Error());
            var launcherExitName = shell is "powershell" or "powershell-korean" or "pwsh-korean" or "powershell-query" or "pwsh-query"
                ? $"Local\\uedt-console-{Guid.NewGuid():N}" : null;
            using var launcherExit = launcherExitName is null ? null :
                new EventWaitHandle(false, EventResetMode.ManualReset, launcherExitName);
            var shellInvokingName = launcherExitName is null ? null : launcherExitName + "-invoking";
            using var shellInvoking = shellInvokingName is null ? null :
                new EventWaitHandle(false, EventResetMode.ManualReset, shellInvokingName);
            string executable, command;
            if (shell == "control")
            {
                executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
                command = Quote(executable) + " /d /c echo CONSOLE_POSITIVE_CONTROL";
            }
            else if (shell is "powershell" or "powershell-file" or "powershell-korean" or "pwsh-korean" or "powershell-query" or "pwsh-query")
            {
                executable = shell is "pwsh-korean" or "pwsh-query"
                    ? Environment.GetEnvironmentVariable("UE_DT_TEST_POWERSHELL7") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell/7/pwsh.exe")
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell/v1.0/powershell.exe");
                // A real interactive shell stays alive after launching WinExe; do not end -Command before its child can attach.
                var values = shell == "powershell-file" ? arguments.Skip(1) : arguments;
                var script = "& " + PowerShellQuote(target) + " " + string.Join(" ", values.Select(PowerShellQuote));
                if (shell == "powershell-file")
                    script = "[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false); " + script +
                        " 2>&1 | Out-File -Encoding utf8 '" + arguments[0].Replace("'", "''") + "'; exit $LASTEXITCODE";
                else if (shell is "powershell-korean" or "pwsh-korean")
                    script = KoreanProofScript(target, arguments[0], arguments[1], SignalInvocation(shellInvokingName!), WaitForLauncher(launcherExitName!));
                else if (shell is "powershell-query" or "pwsh-query")
                    script = QueryProofScript(target, arguments[0], arguments[1], arguments[2],
                        SignalInvocation(shellInvokingName!), WaitForLauncher(launcherExitName!));
                else
                    script = SignalInvocation(shellInvokingName!) + "; " + script + "; " + WaitForLauncher(launcherExitName!);
                command = Quote(executable) + " -NoLogo -NoProfile -NonInteractive -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            }
            else if (shell is "cmd" or "cmd-file")
            {
                executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
                var values = shell == "cmd-file" ? arguments.Skip(1) : arguments;
                var redirect = shell == "cmd-file" ? " 1>" + Quote(arguments[0] + ".out") + " 2>" + Quote(arguments[0] + ".err") : "";
                command = Quote(executable) + " /d /s /c \"" + Quote(target) + " " + string.Join(" ", values.Select(Quote)) + redirect + "\"";
            }
            else
            {
                executable = target;
                command = Quote(target) + " " + string.Join(" ", arguments.Select(Quote));
            }
            // No STARTF_USESTDHANDLES and no handle inheritance: GUI-subsystem children must attach themselves.
            var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>(), Flags = 1, ShowWindow = 0 };
            phase = "create-process";
            if (!CreateProcess(executable, new StringBuilder(command), IntPtr.Zero, IntPtr.Zero, false, 4, IntPtr.Zero, Path.GetDirectoryName(target), ref startup, out process))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            phase = "assign-job";
            if (!AssignProcessToJobObject(job, process.Process)) throw new Win32Exception(Marshal.GetLastWin32Error());
            phase = "resume-process";
            if (ResumeThread(process.Thread) == uint.MaxValue) throw new Win32Exception(Marshal.GetLastWin32Error());
            phase = shellInvoking is null ? "wait-for-process" : "wait-for-shell-invocation";
            var started = Environment.TickCount64;
            string? directScreen = null;
            while (true)
            {
                if (!QueryInformationJobObject(job, 1, out Accounting state, Marshal.SizeOf<Accounting>(), IntPtr.Zero)) throw new Win32Exception(Marshal.GetLastWin32Error());
                if (phase == "wait-for-shell-invocation" && shellInvoking!.WaitOne(0))
                    phase = "wait-for-launcher";
                if (phase == "wait-for-launcher" && launcherExit is not null &&
                    state.TotalProcesses > 1 && state.ActiveProcesses == 1)
                {
                    // Switching the private console code page later can clear its screen buffer.
                    if (shell is "powershell-query" or "pwsh-query" or "powershell-korean" or "pwsh-korean")
                        directScreen = ReadScreen(buffer);
                    launcherExit.Set();
                    phase = "wait-for-shell";
                }
                if (state.ActiveProcesses == 0) break;
                if (Environment.TickCount64 - started > 30000)
                    throw new TimeoutException($"Owned job processes: total={state.TotalProcesses}, active={state.ActiveProcesses}.");
                Thread.Sleep(20);
            }
            phase = "read-exit";
            if (!GetExitCodeProcess(process.Process, out var exit)) throw new Win32Exception(Marshal.GetLastWin32Error());
            phase = "read-screen";
            var screen = ReadScreen(buffer);
            return new
            {
                shell, exitCode = exit, text = screen,
                directScreen,
                standardHandlesInherited = false, screenBufferCapture = true,
                launcherExitSignaled = launcherExit?.WaitOne(0) == true
            };
        }
        finally
        {
            if (job != IntPtr.Zero)
            {
                TerminateJobObject(job, 99);
                var deadline = Environment.TickCount64 + 5000;
                while (QueryInformationJobObject(job, 1, out Accounting state, Marshal.SizeOf<Accounting>(), IntPtr.Zero) && state.ActiveProcesses > 0 && Environment.TickCount64 < deadline)
                    Thread.Sleep(10);
            }
            // Assignment itself can fail (e.g. host job policy). The suspended child is still owned by this exact handle.
            if (process.Process != IntPtr.Zero && GetExitCodeProcess(process.Process, out var code) && code == 259)
            { TerminateProcess(process.Process, 99); WaitForSingleObject(process.Process, 5000); }
            if (process.Thread != IntPtr.Zero) CloseHandle(process.Thread);
            if (process.Process != IntPtr.Zero) CloseHandle(process.Process);
            if (job != IntPtr.Zero) CloseHandle(job);
            if (input != new IntPtr(-1)) CloseHandle(input);
            CloseHandle(buffer); FreeConsole();
        }
    }

    private static string ReadScreen(IntPtr buffer)
    {
        if (!GetConsoleScreenBufferInfo(buffer, out var info)) throw new Win32Exception(Marshal.GetLastWin32Error());
        var characters = new char[info.Size.X * (info.Cursor.Y + 1)];
        if (!ReadConsoleOutputCharacter(buffer, characters, characters.Length, new(0, 0), out var read))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        var raw = new string(characters, 0, read);
        var lines = new List<string>();
        for (var offset = 0; offset < raw.Length; offset += info.Size.X)
            lines.Add(raw.Substring(offset, Math.Min(info.Size.X, raw.Length - offset)).TrimEnd(' ', '\0'));
        return string.Join("\n", lines).Trim();
    }

    private static string Quote(string value) => "\"" + value.Replace("\"", "\\\"") + "\"";
    private static string PowerShellQuote(string value) => "'" + value.Replace("'", "''") + "'";

    private static string WaitForLauncher(string name) =>
        $"$fixtureExit = [Threading.EventWaitHandle]::OpenExisting('{name}'); " +
        "try { if (!$fixtureExit.WaitOne(15000)) { throw 'The console launcher child did not exit' } } finally { $fixtureExit.Dispose() }";

    private static string SignalInvocation(string name) =>
        $"$fixtureInvoking = [Threading.EventWaitHandle]::OpenExisting('{name}'); " +
        "try { [void]$fixtureInvoking.Set() } finally { $fixtureInvoking.Dispose() }";

    private static string QueryProofScript(string target, string codePage, string config, string prefix,
        string signalInvocation, string waitForLauncher) => $$"""
        $ErrorActionPreference = 'Stop'
        $launcher = {{PowerShellQuote(target)}}
        $config = {{PowerShellQuote(config)}}
        $prefix = {{PowerShellQuote(prefix)}}
        $codePage = [int]{{PowerShellQuote(codePage)}}
        $env:UE_DT_OUTPUT_ENCODING = $null
        [Console]::OutputEncoding = [Text.Encoding]::GetEncoding($codePage)
        function Invoke-ExplicitUtf8([string]$nativeArguments) {
            $start = [Diagnostics.ProcessStartInfo]::new($launcher)
            $start.UseShellExecute = $false
            $start.RedirectStandardOutput = $true
            $start.RedirectStandardError = $true
            $start.StandardOutputEncoding = [Text.UTF8Encoding]::new($false, $true)
            $start.StandardErrorEncoding = $start.StandardOutputEncoding
            $start.EnvironmentVariables['UE_DT_OUTPUT_ENCODING'] = 'utf-8'
            $start.Arguments = $nativeArguments
            $process = [Diagnostics.Process]::Start($start)
            try {
                $stdout = $process.StandardOutput.ReadToEndAsync()
                $stderr = $process.StandardError.ReadToEndAsync()
                if (!$process.WaitForExit(10000)) { throw 'Explicit UTF-8 child did not exit' }
                [pscustomobject]@{
                    ExitCode = $process.ExitCode
                    Stdout = $stdout.GetAwaiter().GetResult()
                    Stderr = $stderr.GetAwaiter().GetResult()
                }
            } finally {
                $process.Dispose()
            }
        }
        & {
            $argsForReport = 'doctor --summary --config "' + $config + '"'
            {{signalInvocation}}
            & $launcher doctor --summary --config $config
            {{waitForLauncher}}

            $match = & $launcher --powershell install-location show --config $config |
                ForEach-Object { ConvertFrom-Json $_ } | Select-String '설정의 설치 기본 폴더'
            if ($LASTEXITCODE -ne 0 -or !$match -or $match.Line -notmatch '한글 설치') { throw 'Text pipeline failed' }

            $report = & $launcher --powershell doctor --summary --config $config --format json | Out-String | ConvertFrom-Json
            if ($LASTEXITCODE -ne 0 -or !$report.configReadable -or $report.installLocation[0] -notmatch '한글 설치') {
                throw 'JSON pipeline failed'
            }
            if ($codePage -eq 65001 -or $PSVersionTable.PSEdition -eq 'Desktop') {
                $raw = & $launcher install-location show --config $config | Select-String '설정의 설치 기본 폴더'
                if ($LASTEXITCODE -ne 0 -or !$raw -or $raw.Line -notmatch '한글 설치') {
                    throw "Default Korean text pipeline failed (codePage=$codePage)"
                }

                $source = "$prefix-ue"
                $binaries = Join-Path $source 'Demo/Binaries/Win64'
                [void][IO.Directory]::CreateDirectory($binaries)
                [IO.File]::WriteAllText((Join-Path $source 'Demo.exe'), 'fixture')
                [IO.File]::WriteAllText((Join-Path $binaries 'Demo-Win64-Shipping.exe'), 'fixture')
                $profile = "$prefix-project.json"
                [IO.File]::WriteAllText($profile, '{"schemaVersion":1,"projectId":"demo","displayName":"Demo"}')
                $packageArgs = @('prepare-package', '--source', $source, '--project-profile', $profile,
                    '--version', '1.2.3', '--output-dir', "$prefix-package")
                $prepared = & $launcher @packageArgs 2>&1 | ForEach-Object { $_ }
                if ($LASTEXITCODE -ne 0 -or ($prepared | Where-Object { $_ -is [Management.Automation.ErrorRecord] }) -or
                    ($prepared -join [char]10) -notmatch '패키지를 생성했습니다') {
                    throw "Default package progress was not on stdout (codePage=$codePage, exit=$LASTEXITCODE): $prepared"
                }
            }
            $rawJson = & $launcher doctor --summary --config $config --format json | Out-String | ConvertFrom-Json
            if ($LASTEXITCODE -ne 0 -or $rawJson.installLocation[0] -notmatch '한글 설치') { throw 'Default JSON pipeline failed' }

            $id = [Guid]::NewGuid().ToString('N')
            $badArgs = 'operation status --config "' + $config + '" --id ' + $id
            $utf8Success = Invoke-ExplicitUtf8 ('install-location show --config "' + $config + '"')
            if ($utf8Success.ExitCode -ne 0 -or $utf8Success.Stdout -notmatch '한글 설치' -or $utf8Success.Stderr) {
                throw 'Explicit UTF-8 process stdout failed'
            }
            $utf8Failure = Invoke-ExplicitUtf8 $badArgs
            if ($utf8Failure.ExitCode -ne 1 -or $utf8Failure.Stdout -or $utf8Failure.Stderr -notmatch '지원 ID') {
                throw 'Explicit UTF-8 process stderr failed'
            }
            $redirect = @{ RedirectStandardOutput = "$prefix.out"; RedirectStandardError = "$prefix.err" }
            $failure = Start-Process -FilePath $launcher -ArgumentList $badArgs -Wait -PassThru @redirect
            if ($failure.ExitCode -ne 1 -or (Get-Item -LiteralPath "$prefix.out").Length -ne 0 -or
                (Get-Content -Raw -Encoding UTF8 -LiteralPath "$prefix.err") -notmatch '지원 ID') {
                throw 'Redirected failure lost stderr or exit code'
            }
            $success = Start-Process -FilePath $launcher -ArgumentList $argsForReport -Wait -PassThru @redirect
            if ($success.ExitCode -ne 0 -or (Get-Item -LiteralPath "$prefix.err").Length -ne 0 -or
                (Get-Content -Raw -Encoding UTF8 -LiteralPath "$prefix.out") -notmatch '한글 설치') {
                throw 'Redirected success lost stdout or exit code'
            }
            if ([Console]::OutputEncoding.CodePage -ne $codePage) { throw 'Launcher changed parent encoding' }
        }
        'QUERY_SCREEN_PIPE_FILE_OK'
        exit 0
        """;

    private static string KoreanProofScript(string target, string output, string missing, string signalInvocation, string waitForLauncher) => $$"""
        [Console]::OutputEncoding = [Text.Encoding]::GetEncoding(437)
        $launcher = {{PowerShellQuote(target)}}
        $missing = {{PowerShellQuote(missing)}}
        $file = {{PowerShellQuote(output)}}
        {{signalInvocation}}
        & $launcher doctor --config $missing --format text
        {{waitForLauncher}}
        $text = (& $launcher --powershell doctor --config $missing --format text | ForEach-Object { ConvertFrom-Json $_ }) -join [char]10
        if ($LASTEXITCODE -ne 1 -or $text -notmatch '지원 ID') {
            throw "Text or exit code changed (exit=$LASTEXITCODE; characters=$($text.Length)): $text"
        }
        $stderr = (& $launcher --powershell run --config $missing 2>&1 | ForEach-Object { ConvertFrom-Json $_.ToString() }) -join [char]10
        if ($LASTEXITCODE -ne 1 -or $stderr -notmatch '다음 조치.*지원 ID') { throw 'Korean stderr did not survive' }
        $argumentError = (& $launcher --powershell doctor --format 2>&1 | ForEach-Object { ConvertFrom-Json $_.ToString() }) -join [char]10
        if ($LASTEXITCODE -ne 2 -or $argumentError -notmatch '다음 조치.*지원 ID') { throw 'Argument error lost its standard format' }
        $json = ((& $launcher --powershell doctor --config $missing --format json | ForEach-Object { $_ }) -join [char]10) | ConvertFrom-Json
        if ($LASTEXITCODE -ne 1 -or -not $json.supportId) { throw 'Piped JSON did not parse' }
        $name = 'fixture-' + [Guid]::NewGuid().ToString('N')
        $credential = ((& $launcher --powershell --cli credential status --storage portable --name $name | ForEach-Object { $_ }) -join [char]10) | ConvertFrom-Json
        if ($LASTEXITCODE -ne 1 -or $credential -is [string] -or $credential.ready -ne $false) { throw 'Credential status is not a JSON document' }
        $helpText = (& $launcher --powershell doctor --help | ForEach-Object { ConvertFrom-Json $_ }) -join [char]10
        if ($LASTEXITCODE -ne 0 -or $helpText -notmatch '접속 프로필') { throw 'Doctor help is not decodable text' }
        $build = ((& $launcher --powershell --build-info | ForEach-Object { $_ }) -join [char]10) | ConvertFrom-Json
        if ($LASTEXITCODE -ne 0 -or -not $build.version) { throw 'Build info is not a JSON document' }
        & $launcher --powershell doctor --config $missing --format text | ForEach-Object { ConvertFrom-Json $_ } | Out-File -Encoding utf8 -LiteralPath $file
        $saved = Get-Content -LiteralPath $file -Raw
        if ($LASTEXITCODE -ne 1 -or -not ($saved -match '지원 ID')) { throw 'File text did not survive' }
        if ([Console]::OutputEncoding.CodePage -ne 437) { throw 'Launcher changed parent encoding' }
        'KOREAN_PIPE_FILE_JSON_OK'
        """;
    [StructLayout(LayoutKind.Sequential)] internal struct Coord(short x, short y) { public short X = x; public short Y = y; }
    [StructLayout(LayoutKind.Sequential)] private struct Rectangle { public short Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct BufferInfo { public Coord Size, Cursor; public short Attributes; public Rectangle Window; public Coord Maximum; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct StartupInfo
    {
        public int Size; public string? Reserved, Desktop, Title; public int X, Y, XSize, YSize, XCount, YCount, FillAttribute, Flags;
        public short ShowWindow, ReservedSize; public IntPtr ReservedPointer, Input, Output, Error;
    }
    [StructLayout(LayoutKind.Sequential)] private struct ProcessInformation { public IntPtr Process, Thread; public uint ProcessId, ThreadId; }
    [StructLayout(LayoutKind.Sequential)] private struct BasicLimits { public long UserTime, JobTime; public uint LimitFlags; public UIntPtr Minimum, Maximum; public uint ActiveLimit; public UIntPtr Affinity; public uint Priority, Scheduling; }
    [StructLayout(LayoutKind.Sequential)] private struct IoCounters { public ulong Read, Write, Other, ReadBytes, WriteBytes, OtherBytes; }
    [StructLayout(LayoutKind.Sequential)] private struct ExtendedLimits { public BasicLimits Basic; public IoCounters Io; public UIntPtr ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory; }
    [StructLayout(LayoutKind.Sequential)] private struct Accounting { public long User, Kernel, PeriodUser, PeriodKernel; public uint PageFaults, TotalProcesses, ActiveProcesses, Terminated; }
    [DllImport("kernel32.dll")] internal static extern IntPtr GetStdHandle(int id);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool SetStdHandle(int id, IntPtr value);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateFileW", SetLastError = true)] internal static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool AllocConsole();
    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool FreeConsole();
    [DllImport("kernel32.dll")] private static extern IntPtr GetConsoleWindow();
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetConsoleScreenBufferSize(IntPtr buffer, Coord size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetConsoleScreenBufferInfo(IntPtr buffer, out BufferInfo info);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "ReadConsoleOutputCharacterW", SetLastError = true)] private static extern bool ReadConsoleOutputCharacter(IntPtr buffer, [Out, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.U2, SizeParamIndex = 2)] char[] text, int length, Coord start, out int read);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateProcessW", SetLastError = true)] private static extern bool CreateProcess(string application, StringBuilder command, IntPtr processSecurity, IntPtr threadSecurity, bool inheritHandles, uint flags, IntPtr environment, string? directory, ref StartupInfo startup, out ProcessInformation process);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint ResumeThread(IntPtr thread);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetExitCodeProcess(IntPtr process, out uint code);
    [DllImport("kernel32.dll")] private static extern bool TerminateProcess(IntPtr process, uint code);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr process, uint milliseconds);
    [DllImport("kernel32.dll")] private static extern bool TerminateJobObject(IntPtr job, uint code);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateJobObject(IntPtr security, string? name);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetInformationJobObject(IntPtr job, int kind, ref ExtendedLimits limits, int size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool QueryInformationJobObject(IntPtr job, int kind, out Accounting info, int size, IntPtr returned);
}
