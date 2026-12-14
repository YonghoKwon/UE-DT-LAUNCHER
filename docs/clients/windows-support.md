# Windows 공용 PC와 런처 복구

**관리자 또는 지정된 PC 담당자**가 공용 위치에 portable 런처를 배치하거나, 자체 업데이트를 사용할 수 없어 수동 교체할 때 사용합니다. 일반 PC의 평소 업무는 [Windows 사용자 안내](windows.md)를 참고합니다.

| 준비할 값 | 확인 방법 |
|---|---|
| 승인 ZIP·배치 도구·등록 프로필 | 회사 반영 가이드에 표시된 파일과 승인 SHA-256 |
| 공용 런처 폴더 | `Get-PSDrive -PSProvider FileSystem`으로 확인한 로컬 NTFS 드라이브 |
| 실제 사용자와 설정 | `whoami` 및 아래 바로가기 조회 |
| 사용자 프로필·TEMP | `[Environment]::GetFolderPath('LocalApplicationData')`, `[IO.Path]::GetTempPath()` |

## 공용 위치 준비

공용 portable PC는 [회사 반영 가이드](../operations/company-update-guide.md)의 승인된 공용 폴더 배치 단계를 사용합니다. 관리자는 공용 EXE와 프로필을 배치하고 사용자에게 읽기·실행 권한을 부여합니다. 등록은 실제 앱을 사용할 계정의 일반 PowerShell이나 탐색기에서 진행합니다. 관리자 승인(UAC)이 필요한 공용 폴더 준비는 승인된 대상 장비에서 별도로 검증합니다.

`prepare-launcher-folder.ps1 -Start`는 런처를 사용할 계정의 **일반 PowerShell**에서만 사용합니다. 관리자 PowerShell이면 `-Start`를 빼고 배치하고, 실제 사용자로 돌아가 EXE를 엽니다. 현재 사용자가 쓸 수 있는 LocalAppData와 임시경로가 있는지 확인합니다. [등록 시작](windows.md#시작과-바로가기)

- **정상 결과** — 일반 실행 계정에 승인된 위치의 런처가 열립니다.
- **안 되면** — 실제 계정과 폴더 권한을 확인하고 관리자 PowerShell에서는 `-Start`를 생략합니다.

## 바로가기 조회와 재생성

`DT Launcher.lnk`의 `TargetPath`, `Arguments`, `WorkingDirectory`를 조회합니다. 표시된 파일 이름이 다르면 예시의 링크 이름을 바꿉니다.

```powershell
$Shell = New-Object -ComObject WScript.Shell
foreach ($Folder in @([Environment]::GetFolderPath('DesktopDirectory'), [Environment]::GetFolderPath('Programs'))) {
    if (!$Folder) { continue }
    $LinkPath = Join-Path $Folder 'DT Launcher.lnk'
    if (Test-Path -LiteralPath $LinkPath -PathType Leaf) {
        $Shell.CreateShortcut($LinkPath) | Select-Object TargetPath, Arguments, WorkingDirectory
    }
}
```

확인한 EXE와 등록 설정의 절대 경로로 바로가기를 생성합니다. 기존 링크가 확인되지 않으면 결과가 가리키는 경로를 별도로 조사합니다.

```powershell
$Launcher = 'E:\Demo\Launcher\UeDtLauncher.exe'
$Config = 'E:\Demo\UserSetup\launcher.config.json'
& $Launcher shortcuts create --config $Config | Out-Host
```

- **정상 결과** — 현재 런처와 등록 설정을 가리키는 링크가 생성됩니다.
- **안 되면** — 대상·설정이 다른 기존 링크는 보존하고 결과에 표시된 경로를 확인합니다.

## 수동 복구

1. 런처와 UE 앱을 정상 종료합니다. 현재 사용하는 설정을 기록합니다.
2. 서명·버전·SHA-256을 확인할 수 있는 승인 ZIP과 해당 릴리스의 [회사 반영 가이드](../operations/company-update-guide.md)를 준비합니다. 기존 실행 파일을 백업하고 승인된 교체 절차를 사용합니다.
3. 실제 사용자로 기존 바로가기를 열고 **설정 → 정보**와 **연결 진단**을 확인합니다. 실패 시 교체 작업의 백업을 복원한 뒤 같은 등록 설정에서 연결을 확인합니다.

승인 가이드에서 지시한 교체 블록을 같은 PowerShell에서 실행합니다. 저장소에서 이 블록을 재검증할 때는 [자동 검증용 블록](windows.md#수동-교체-자동-검증-블록)을 사용합니다. `Candidate`는 검증된 새 EXE, `Target`은 현재 EXE입니다. 두 파일의 위치를 확인하고 일반 실행 사용자로 돌아가 연결을 점검합니다.

- **정상 결과** — 실제 사용자가 기존 링크에서 승인된 버전과 연결 상태를 확인할 수 있습니다.
- **안 되면** — 교체 백업을 복원하고 같은 등록 설정으로 연결을 확인합니다.
