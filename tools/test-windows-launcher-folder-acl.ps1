$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$fixture = if ($env:UE_DT_CI_NTFS_ROOT) { $env:UE_DT_CI_NTFS_ROOT } else { [IO.Path]::GetTempPath() }
$root = Join-Path $fixture ('launcher-folder-acl-' + [Guid]::NewGuid().ToString('N'))
$account = [Security.Principal.WindowsIdentity]::GetCurrent().User
$users = [Security.Principal.SecurityIdentifier]::new('S-1-5-32-545')
$creator = [Security.Principal.SecurityIdentifier]::new('S-1-3-0')
$acl = [Security.AccessControl.DirectorySecurity]::new()
$acl.SetOwner($account)
$acl.SetAccessRuleProtection($true,$false)
$acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
    $account,'FullControl','ContainerInherit,ObjectInherit','None','Allow'))
[void][IO.Directory]::CreateDirectory($root,$acl)
$state = [IO.Directory]::CreateDirectory((Join-Path $root 'launcher-update-state')).FullName
$staging = [IO.Directory]::CreateDirectory((Join-Path $root 'staging')).FullName
$sibling = [IO.Directory]::CreateDirectory((Join-Path $staging 'project-data')).FullName
$owners = @{}
foreach ($path in @($root,$state,$staging)) {
    $owners[$path] = (Get-Acl -LiteralPath $path).GetOwner([Security.Principal.SecurityIdentifier])
    $itemAcl = [IO.Directory]::GetAccessControl($path,[Security.AccessControl.AccessControlSections]::Access)
    $itemAcl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
        $users,([Security.AccessControl.FileSystemRights]0x200AF),'Allow'))
    $itemAcl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
        $creator,'FullControl','ContainerInherit,ObjectInherit','InheritOnly','Allow'))
    [IO.Directory]::SetAccessControl($path,$itemAcl)
}
$siblingAcl = (Get-Acl -LiteralPath $sibling).Sddl
Add-Type -TypeDefinition (Get-Content -LiteralPath (Join-Path $repo 'scripts/WindowsLauncherFolderAcl.cs') -Raw -Encoding UTF8)
$type = [UeDtLauncher.WindowsLauncherFolderAcl]
$flags = [Reflection.BindingFlags]'NonPublic,Static'
$add = $type.GetMethod('Add',$flags)
$apply = $type.GetMethod('ApplyPlans',$flags)
$requireFolder = $type.GetMethod('RequireSupportedFolder',$flags)
$prepareTarget = [IO.Directory]::CreateDirectory((Join-Path $root 'prepare-target')).FullName
[void]$requireFolder.Invoke($null,[object[]]@([string]$prepareTarget,$false))
[IO.File]::WriteAllText((Join-Path $prepareTarget 'unrelated.txt'),'fixture')
$prepareRejected = $false
try { [void]$requireFolder.Invoke($null,[object[]]@([string]$prepareTarget,$false)) }
catch { $prepareRejected = $_.Exception.GetBaseException() -is [IO.IOException] }
if (!$prepareRejected) { throw 'Prepare accepted a nonempty folder without a launcher.' }
[void]$requireFolder.Invoke($null,[object[]]@([string]$prepareTarget,$true))

$handles = [Collections.Generic.List[Microsoft.Win32.SafeHandles.SafeFileHandle]]::new()
$plans = [Activator]::CreateInstance($add.GetParameters()[4].ParameterType)
$start = [Diagnostics.ProcessStartInfo]::new()
$start.FileName = Join-Path ([Environment]::SystemDirectory) 'ping.exe'
$start.Arguments = '-n 30 127.0.0.1'
$start.WorkingDirectory = $root
$start.UseShellExecute = $false
$start.CreateNoWindow = $true
$holder = [Diagnostics.Process]::Start($start)
$lockPath = Join-Path $state 'general.lock'
$lock = [IO.File]::Open($lockPath,'CreateNew','ReadWrite','None')
try {
    # Exercise the actual DACL transaction on caller-owned directories. The
    # public entry point separately requires an elevated administrator.
    foreach ($path in @($root,$state,$staging)) {
        [void]$add.Invoke($null,[object[]]@([string]$path,$true,$account.PSObject.BaseObject,
            $handles.PSObject.BaseObject,$plans.PSObject.BaseObject))
    }
    [void]$add.Invoke($null,[object[]]@([string]$lockPath,$false,$account.PSObject.BaseObject,
        $handles.PSObject.BaseObject,$plans.PSObject.BaseObject))
    $before = (Get-Acl -LiteralPath $root).Sddl
    $expired = $false
    try {
        [void]$apply.Invoke($null,[object[]]@($plans.PSObject.BaseObject,[DateTime]::UtcNow.AddSeconds(-1).Ticks,$null))
    } catch {
        $expired = $_.Exception.GetBaseException() -is [TimeoutException]
    }
    if (!$expired -or (Get-Acl -LiteralPath $root).Sddl -ne $before) {
        throw 'The expired administrator command changed the folder.'
    }
    $rollback = [Activator]::CreateInstance($add.GetParameters()[4].ParameterType)
    $rollback.Add($plans[1])
    $invalid = [Activator]::CreateInstance($plans[1].GetType(),$true)
    $fields = [Reflection.BindingFlags]'NonPublic,Instance'
    $invalid.GetType().GetField('Handle',$fields).SetValue(
        $invalid,[Microsoft.Win32.SafeHandles.SafeFileHandle]::new([IntPtr]::Zero,$false))
    foreach ($name in 'Original','Replacement') {
        $field = $invalid.GetType().GetField($name,$fields)
        $field.SetValue($invalid,$field.GetValue($plans[1]))
    }
    $rollback.Add($invalid)
    $beforeState = (Get-Acl -LiteralPath $state).Sddl
    $rolledBack = $false
    try { [void]$apply.Invoke($null,[object[]]@($rollback.PSObject.BaseObject,[long]0,$null)) }
    catch { $rolledBack = $_.Exception.GetBaseException() -is [ComponentModel.Win32Exception] }
    if (!$rolledBack -or (Get-Acl -LiteralPath $state).Sddl -ne $beforeState) {
        throw 'The first DACL was not restored after a later handle failed.'
    }
    [void]$apply.Invoke($null,[object[]]@($plans.PSObject.BaseObject,[long]0,$null))
    foreach ($path in @($root,$state,$staging)) {
        $actual = Get-Acl -LiteralPath $path
        if (!$actual.AreAccessRulesProtected -or $actual.GetOwner([Security.Principal.SecurityIdentifier]) -ne $owners[$path]) {
            throw "The DACL is not protected or the original owner changed for $(Split-Path $path -Leaf)."
        }
        $rules = @($actual.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier]) |
            Where-Object { $_.IdentityReference -eq $users })
        if ($rules.Count -ne 1 -or ($rules[0].FileSystemRights -band 0x200AF) -ne 0x200A9) {
            throw 'Users did not retain read/execute with file and folder creation removed.'
        }
    }
    if ((Get-Acl -LiteralPath $sibling).Sddl -ne $siblingAcl) { throw 'The unrelated staging ACL changed.' }
    if (!(Get-Acl -LiteralPath $lockPath).AreAccessRulesProtected) { throw 'The held state lock ACL was not updated.' }
    Write-Output 'PASS: Windows PowerShell 5.1 repaired an in-use folder and lock, preserved sibling ACL, rejected expiration, and restored the DACL on failure.'
} finally {
    foreach ($handle in $handles) { $handle.Dispose() }
    $lock.Dispose()
    if (!$holder.HasExited) { $holder.Kill(); $holder.WaitForExit() }
    $holder.Dispose()
}

$shell = Join-Path ([Environment]::SystemDirectory) 'WindowsPowerShell/v1.0/powershell.exe'
$prepare = Join-Path $repo 'scripts/prepare-launcher-folder.ps1'
$drive = [IO.Path]::GetPathRoot($root)
$name = $account.Translate([Security.Principal.NTAccount]).Value
$null = & $shell -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $prepare -LauncherFolder $drive -RunAsAccount $name
if ($LASTEXITCODE -ne 1) { throw 'Preparation did not report failure via its process exit code.' }
