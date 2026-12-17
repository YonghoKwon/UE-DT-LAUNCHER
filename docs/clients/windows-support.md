<a id="windows-공용-pc와-런처-복구"></a>

# 여러 계정이 함께 쓰는 Windows 런처 클라이언트와 런처 복구

**관리자 또는 지정된 PC 담당자**가 공용 위치에 portable 런처를 배치하거나 자체 업데이트 오류를 확인할 때 사용합니다. 일반 설치와 실행은 [Windows 사용자 안내](windows.md)를 참고하세요.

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

## 업데이트 실패 후 확인

1. **업데이트 확인**에서 실행 버전, 활성 슬롯과 온라인 상태를 봅니다. **업데이트 복구 확인 중**에는 전달용 ID와 **지원 ID 복사**가 숨겨집니다. 확인이 끝나면 표시된 ID를 복사합니다. 복구 ID와 별도로 발급된 확인 ID는 **자세히 · 업데이트 확인 지원 ID**와 로그에서 확인할 수 있습니다. 잠금 등으로 복구 확인이 끝나지 않으면 전달용 ID가 표시되지 않을 수 있습니다. 창에 **다시 확인**이 있으면 다른 런처나 업데이트 작업이 끝난 뒤 누릅니다.
2. [회사 반영 안내](../operations/company-update-guide.md)의 해당 장에서 승인 버전을 대조합니다. 실행 파일과 `launcher-base-approval.json`은 직접 교체하지 않습니다.
3. **업데이트 확인** 또는 **설정 → 일반**에 **업데이트 전으로 되돌리기**가 표시되면 누릅니다. 진행 중인 작업을 마치고 **다시 적용**을 누릅니다. 다시 열린 런처의 **업데이트 확인**에서 활성 버전과 온라인 연결을 봅니다.

1.2.3에서 1.2.4로 처음 시작할 때 실패해 1.2.3으로 열리면, 승인된 1.2.4 가이드 7장의 General EXE 해시가 들어 있는 세 줄을 사용합니다.

- **정상 결과** — 실제 사용자가 기존 링크에서 승인된 버전과 연결 상태를 확인할 수 있습니다.
- **안 되면** — 직전 정상 버전에서 다시 열렸는지 확인하고, 지원 ID와 업데이트 확인 결과를 배포 담당자에게 전달합니다.
