using System.ComponentModel;
using System.Diagnostics;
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

    internal static string BuildElevationCommand(string root, string sid) =>
        $"$folder={PathArgument(root)}; $sid={PathArgument(sid)};\r\n" +
        """
        # Repair only the verified launcher's update folders for this Windows account.
        $ErrorActionPreference='Stop'
        $env:PATH=[Environment]::SystemDirectory
        $env:PSModulePath=[IO.Path]::Combine($PSHOME,'Modules')
        $temp=$null
        try {
            $identity=[Security.Principal.WindowsIdentity]::GetCurrent()
            if (-not ([Security.Principal.WindowsPrincipal]::new($identity)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
                throw '관리자 PowerShell이 필요합니다.'
            }
            $systemTemp=[IO.Path]::Combine([IO.Directory]::GetParent([Environment]::SystemDirectory).FullName,'Temp')
            if (([IO.File]::GetAttributes($systemTemp) -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                throw 'Windows 임시 폴더가 링크입니다.'
            }
            $security=[Security.AccessControl.DirectorySecurity]::new()
            $security.SetOwner($identity.User)
            $security.SetAccessRuleProtection($true,$false)
            foreach ($allowed in @($identity.User,[Security.Principal.SecurityIdentifier]::new('S-1-5-18'))) {
                $security.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($allowed,'FullControl','ContainerInherit,ObjectInherit','None','Allow'))
            }
            $temp=[IO.Path]::Combine($systemTemp,'UeDtLauncher-'+[Guid]::NewGuid().ToString('N'))
            [IO.Directory]::CreateDirectory($temp,$security) | Out-Null
            if (([IO.File]::GetAttributes($temp) -band [IO.FileAttributes]::ReparsePoint) -ne 0 -or
                [IO.Directory]::GetAccessControl($temp).GetSecurityDescriptorSddlForm('Access,Owner') -ne $security.GetSecurityDescriptorSddlForm('Access,Owner')) {
                throw '관리자 전용 임시 폴더를 확인할 수 없습니다.'
            }
            $env:TEMP=$temp
            $env:TMP=$temp
            $code=@'
        """ + "\r\n" + ReadResource("WindowsLauncherFolderAcl.cs") + "\r\n" +
        """
        '@
            Add-Type -TypeDefinition $code
            if (-not [UeDtLauncher.WindowsLauncherFolderAcl]::Apply($folder,$sid,$false,$true)) {
                Write-Output '❌ 권한 조치를 취소했습니다.'
                exit 2
            }
            Write-Output '✅ 업데이트 폴더 권한 확인 완료'
            exit 0
        } catch {
            Write-Output ('❌ 업데이트 폴더 권한 확인 실패 · ' + ($_.Exception.GetBaseException().Message -replace '[\r\n]+',' '))
            exit 1
        } finally {
            if ($temp -and [IO.Directory]::Exists($temp)) {
                try { [IO.Directory]::Delete($temp) } catch { }
            }
        }
        """;

    internal static async Task<int> ElevateAsync(string root, string sid)
    {
        var system = Environment.SystemDirectory;
        var executable = Path.Combine(system, "WindowsPowerShell", "v1.0", "powershell.exe");
        RuntimeDataPolicy.CheckLinks(executable);
        var command = BuildElevationCommand(root, sid);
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
        catch (Win32Exception error) when (error.NativeErrorCode == 1223) { return 2; }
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
