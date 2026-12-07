using System.Text;

namespace UeDtLauncher;

internal static class WindowsUpdateFolderInstructions
{
    internal const string FileName = "launcher-folder-instructions.txt";

    internal static string Format(string root, string account) =>
        $"업데이트 폴더 {root}\n실행 계정 {account}\n" +
        "관리자는 Release에서 받은 ZIP의 SHA-256을 먼저 확인하세요.\n" +
        "실행 전에 블록의 내용, 대상 폴더와 계정을 확인하세요.\n" +
        "아래 블록에 ZIP 전체 경로와 Release 페이지 또는 SHA256SUMS.txt의 해시를 넣고 관리자 Windows PowerShell 5.1에 붙여 실행하세요.\n" +
        Command(root, account) + "\n" +
        "이 스크립트는 업데이트 폴더의 상속을 끊고, 일반 계정의 쓰기 권한을 제거하며 실행 계정에 수정 권한을 줍니다.\n" +
        "권한 조치가 끝나면 런처에서 [다시 확인]을 누르세요.";

    internal static string Command(string root, string account) =>
        $$"""
        & {
            $zip = '<Release ZIP 전체 경로>'
            $expected = '<Release의 SHA-256 값>'
            $folder = {{PathArgument(root)}}
            $account = {{PathArgument(account)}}
            $ErrorActionPreference = 'Stop'
            $ProgressPreference = 'SilentlyContinue'
            try {
                if ($expected -notmatch '\A[0-9a-fA-F]{64}\z') { throw 'Release ZIP의 SHA-256 값을 입력하세요.' }
                $parent = [Environment]::SystemDirectory
                for ($dir = [IO.DirectoryInfo]::new($parent); $dir; $dir = $dir.Parent) {
                    if ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Windows 시스템 경로에 링크가 있습니다.' }
                }
                $trusted = 'S-1-5-32-544', 'S-1-5-18', 'S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464'
                $parentAcl = [Security.AccessControl.RawSecurityDescriptor]::new((Get-Acl -LiteralPath $parent).GetSecurityDescriptorBinaryForm(), 0)
                $unsafeGrant = $parentAcl.DiscretionaryAcl | Where-Object {
                    $_ -isnot [Security.AccessControl.QualifiedAce] -or
                    ($_.AceQualifier -eq 'AccessAllowed' -and ([int]$_.AceFlags -band [int][Security.AccessControl.AceFlags]::InheritOnly) -eq 0 -and
                        ($_.AccessMask -band 0x500D0156) -ne 0 -and $_.SecurityIdentifier.Value -notin $trusted)
                }
                if ($null -eq $parentAcl.DiscretionaryAcl -or $parentAcl.Owner.Value -notin $trusted -or $unsafeGrant) {
                    throw 'Windows 시스템 폴더의 권한을 확인해 주세요.'
                }
                $work = Join-Path $parent ('UeDtLauncher-repair-' + [Guid]::NewGuid().ToString('N'))
                if (Test-Path -LiteralPath $work) { throw '작업 폴더가 이미 있습니다.' }
                $acl = [Security.AccessControl.DirectorySecurity]::new()
                $acl.SetSecurityDescriptorSddlForm('O:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)')
                [void][IO.Directory]::CreateDirectory($work, $acl)
                $actual = Get-Acl -LiteralPath $work
                if ((Get-Item -LiteralPath $work -Force).Attributes -band [IO.FileAttributes]::ReparsePoint -or
                    $actual.GetSecurityDescriptorSddlForm('Owner,Access') -cne $acl.GetSecurityDescriptorSddlForm('Owner,Access') -or
                    [IO.Directory]::GetFileSystemEntries($work).Length -ne 0) {
                    throw '관리자 전용 작업 폴더를 확인할 수 없습니다.'
                }
                $copy = Join-Path $work 'release.zip'
                Copy-Item -LiteralPath $zip -Destination $copy
                if ((Get-FileHash -LiteralPath $copy -Algorithm SHA256).Hash -ne $expected) {
                    throw '작업 폴더에 복사한 ZIP의 SHA-256이 일치하지 않습니다.'
                }
                $expanded = Join-Path $work 'release'
                $ps = Join-Path $parent 'WindowsPowerShell\v1.0\powershell.exe'
                Push-Location -LiteralPath $work
                try {
                    Expand-Archive -LiteralPath $copy -DestinationPath $expanded
                    $prepare = Join-Path $expanded 'prepare-launcher-folder.ps1'
                    $null = & $ps -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $prepare -LauncherFolder $folder -RunAsAccount $account 2>&1
                    if ($LASTEXITCODE -ne 0) { throw '준비 스크립트가 실패했습니다. 관리자 PowerShell에서 보호 작업 폴더를 확인하세요.' }
                } finally {
                    Pop-Location
                }
                # Remove-Item -LiteralPath $work -Recurse -Force  # 필요한 경우에만 주석을 지우세요.
                Write-Output 'OK'
            } catch {
                Write-Output ('FAIL ' + ($_.Exception.GetBaseException().Message -replace '[\r\n]+', ' '))
            }
        }
        """;

    private static string PathArgument(string value) => value.All(character => character is >= ' ' and <= '~' and not '\'')
        ? $"'{value}'"
        : $"([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{Convert.ToBase64String(Encoding.UTF8.GetBytes(value))}')))";
}
