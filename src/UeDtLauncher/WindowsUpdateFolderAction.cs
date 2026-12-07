using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;

namespace UeDtLauncher;

[SupportedOSPlatform("windows")]
internal static class WindowsUpdateFolderAction
{
    internal const string ScriptName = "repair-launcher-folder.ps1";
    internal const string InstructionsName = "런처 폴더 권한 조치.txt";
    internal const string RunScript = "& \"$([Environment]::SystemDirectory)\\WindowsPowerShell\\v1.0\\powershell.exe\"" +
        " -NoProfile -ExecutionPolicy Bypass -File ";
    internal const int Cancelled = 2;
    internal const int TimedOut = 3;
    private static readonly TimeSpan ApprovalTimeout = TimeSpan.FromSeconds(90);

    internal static string RepairInstructions(string root, string account) =>
        "관리자 PowerShell에서 Windows ZIP의 준비 스크립트를 실행하세요.\n" +
        RunScript + $"'.\\prepare-launcher-folder.ps1' -LauncherFolder {PathArgument(root)} -RunAsAccount {PathArgument(account)}";

    internal static string BoundScript(string root, string sid) => Regex.Replace(ReadResource("prepare-launcher-folder.ps1"),
        "__UE_DT_ACL_SOURCE__|'__UE_DT_ACL_FOLDER__'|'__UE_DT_ACL_ACCOUNT__'", match => match.Value switch
        {
            "__UE_DT_ACL_SOURCE__" => ReadResource("WindowsLauncherFolderAcl.cs"),
            "'__UE_DT_ACL_FOLDER__'" => PathArgument(root),
            _ => PathArgument(sid)
        });

    internal static string SavedScriptCommand(string? directory) =>
        RunScript + PathArgument(directory is null ? @".\repair-launcher-folder.ps1" : Path.Combine(directory, ScriptName));

    internal static string BuildElevationCommand(string source, string hash, int size, string root, string sid, long expiry) =>
        FormattableString.Invariant($"$source={PathArgument(source)}; $hash='{hash}'; $size={size};\r\n$folder={PathArgument(root)}; $sid={PathArgument(sid)}; $expiry={expiry};\r\n") +
        """
        # Verify the launcher helper, then run it from a private administrator directory.
        $ErrorActionPreference='Stop'
        $temp=$null; $target=$null; $private=$false
        try {
            if ([DateTime]::UtcNow.Ticks -ge $expiry) { throw [TimeoutException]::new() }
            $identity=[Security.Principal.WindowsIdentity]::GetCurrent()
            if (-not ([Security.Principal.WindowsPrincipal]::new($identity)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
                throw '관리자 PowerShell이 필요합니다.'
            }
            $sha=[Security.Cryptography.SHA256]::Create()
            $stream=[IO.File]::OpenRead($source)
            try {
                if ($stream.Length -ne $size) { throw '조치 파일 크기가 다릅니다.' }
                $payload=([IO.BinaryReader]::new($stream)).ReadBytes($size)
            } finally { $stream.Dispose() }
            if ([BitConverter]::ToString($sha.ComputeHash($payload)).Replace('-','') -cne $hash) { throw '조치 파일 해시가 다릅니다.' }
            $systemTemp=[IO.Path]::Combine([Environment]::GetFolderPath('Windows'),'Temp')
            if (([IO.File]::GetAttributes($systemTemp) -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                throw 'Windows 임시 폴더가 링크입니다.'
            }
            $admin=$identity.User.Value
            $security=[Security.AccessControl.DirectorySecurity]::new()
            $security.SetSecurityDescriptorSddlForm("O:${admin}D:P(A;OICI;FA;;;${admin})(A;OICI;FA;;;SY)")
            $temp=[IO.Path]::Combine($systemTemp,'UeDtLauncher-'+[Guid]::NewGuid().ToString('N'))
            [void][IO.Directory]::CreateDirectory($temp,$security)
            if (([IO.File]::GetAttributes($temp) -band [IO.FileAttributes]::ReparsePoint) -ne 0 -or
                [IO.Directory]::GetAccessControl($temp).GetSecurityDescriptorSddlForm('Access,Owner') -ne $security.GetSecurityDescriptorSddlForm('Access,Owner')) {
                throw '관리자 전용 임시 폴더를 확인할 수 없습니다.'
            }
            $private=$true
            $target=[IO.Path]::Combine($temp,'repair.ps1')
            $writer=[IO.File]::Open($target,'CreateNew','Write','None')
            try { $writer.Write($payload,0,$payload.Length) } finally { $writer.Dispose() }
            $stream=[IO.File]::OpenRead($target)
            try {
                if ([BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-','') -cne $hash) {
                    throw '관리자용 조치 파일 해시가 다릅니다.'
                }
                $env:TMP=$env:TEMP=$temp
                & $target $folder $sid $expiry
                exit $LASTEXITCODE
            } finally { $stream.Dispose() }
        } catch {
            if ($_.Exception.GetBaseException() -is [TimeoutException]) {
                Write-Output '❌ 관리자 확인 시간이 지났습니다.'
                exit 3
            }
            Write-Output ('❌ 업데이트 폴더 권한 확인 실패 · ' + ($_.Exception.GetBaseException().Message -replace '[\r\n]+',' '))
            exit 1
        } finally {
            if ($private) {
                try { if ($target) { [IO.File]::Delete($target) }; [IO.Directory]::Delete($temp) } catch { }
            }
        }
        """;

    private static byte[] BuildProtectedScript() => [..Encoding.UTF8.Preamble.ToArray(), ..Encoding.UTF8.GetBytes(
        """
        param([string]$folder,[string]$sid,[long]$expiry)
        $ErrorActionPreference='Stop'
        $env:PATH=[Environment]::SystemDirectory
        $env:PSModulePath=[IO.Path]::Combine($PSHOME,'Modules')
        try {
            if ([DateTime]::UtcNow.Ticks -ge $expiry) { throw [TimeoutException]::new() }
            $code=@'
        """ + "\r\n" + ReadResource("WindowsLauncherFolderAcl.cs") + "\r\n" +
        """
        '@
            Add-Type -TypeDefinition $code
            if (-not [UeDtLauncher.WindowsLauncherFolderAcl]::Apply($folder,$sid,$false,$true,$expiry)) {
                Write-Output '❌ 권한 조치를 취소했습니다.'
                exit 2
            }
            Write-Output '✅ 업데이트 폴더 권한 확인 완료'
            exit 0
        } catch {
            if ($_.Exception.GetBaseException() -is [TimeoutException]) {
                Write-Output '❌ 관리자 확인 시간이 지났습니다.'
                exit 3
            }
            Write-Output ('❌ 업데이트 폴더 권한 확인 실패 · ' + ($_.Exception.GetBaseException().Message -replace '[\r\n]+',' '))
            exit 1
        }
        """)];

    internal static async Task<int> ElevateAsync(string root, string sid)
    {
        var expiry = DateTime.UtcNow.Add(ApprovalTimeout).Ticks;
        var source = Path.Combine(Path.GetTempPath(), $"launcher-folder-action-{Guid.NewGuid():N}.ps1");
        var payload = BuildProtectedScript();
        var created = false;
        try
        {
            using (var file = new FileStream(source, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                file.Write(payload);
            }
            var command = BuildElevationCommand(source, Convert.ToHexString(SHA256.HashData(payload)), payload.Length, root, sid, expiry);
            return await WaitForElevationAsync(Task.Run(() => RunElevationAsync(command)), ApprovalTimeout.Add(TimeSpan.FromSeconds(5)))
                .ConfigureAwait(false);
        }
        finally
        {
            try { if (created) File.Delete(source); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    internal static async Task<int> WaitForElevationAsync(Task<int> operation, TimeSpan timeout)
    {
        try { return await operation.WaitAsync(timeout).ConfigureAwait(false); }
        catch (TimeoutException)
        {
            // ShellExecute may still be waiting for the secure desktop. The command
            // has its own expiry and cannot begin a repair after the deadline.
            _ = operation.ContinueWith(static task => { _ = task.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return TimedOut;
        }
    }

    private static async Task<int> RunElevationAsync(string command)
    {
        var system = Environment.SystemDirectory;
        var executable = Path.Combine(system, "WindowsPowerShell", "v1.0", "powershell.exe");
        RuntimeDataPolicy.CheckLinks(executable);
        if (command.Length > 29000) throw new IOException("관리자 실행에 필요한 경로가 너무 깁니다.");
        var start = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = system,
            UseShellExecute = true,
            Verb = "runas"
        };
        foreach (var arg in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", command })
            start.ArgumentList.Add(arg);
        try
        {
            using var process = Process.Start(start) ?? throw new IOException("관리자 PowerShell을 열 수 없습니다.");
            await process.WaitForExitAsync().ConfigureAwait(false);
            return process.ExitCode;
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 1223) { return Cancelled; }
    }

    private static string PathArgument(string value) => value.All(character => character is >= ' ' and <= '~' and not '\'')
        ? $"'{value}'"
        : $"([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{Convert.ToBase64String(Encoding.UTF8.GetBytes(value))}')))";

    private static string ReadResource(string name)
    {
        using var stream = typeof(WindowsUpdateFolderAction).Assembly.GetManifestResourceStream(name)
            ?? throw new IOException("관리자 조치 파일을 읽을 수 없습니다.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
