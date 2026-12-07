using System.Text;

namespace UeDtLauncher;

internal static class WindowsUpdateFolderInstructions
{
    internal const string FileName = "launcher-folder-instructions.txt";

    internal static string Format(string root, string account) =>
        $"업데이트 폴더 {root}\n실행 계정 {account}\n" +
        "관리자는 Release에서 받은 ZIP의 SHA-256을 먼저 확인하세요.\n" +
        "ZIP을 푼 폴더에서 관리자 Windows PowerShell로 아래 명령을 실행하세요.\n" +
        Command(root, account) + "\n" +
        "이 스크립트는 업데이트 폴더의 상속을 끊고, 일반 계정의 쓰기 권한을 제거하며 실행 계정에 수정 권한을 줍니다.\n" +
        "권한 조치가 끝나면 런처에서 [다시 확인]을 누르세요.";

    internal static string Command(string root, string account) =>
        "& \"$([Environment]::SystemDirectory)\\WindowsPowerShell\\v1.0\\powershell.exe\"" +
        $" -NoProfile -ExecutionPolicy Bypass -File '.\\prepare-launcher-folder.ps1' -LauncherFolder {PathArgument(root)} -RunAsAccount {PathArgument(account)}";

    private static string PathArgument(string value) => value.All(character => character is >= ' ' and <= '~' and not '\'')
        ? $"'{value}'"
        : $"([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{Convert.ToBase64String(Encoding.UTF8.GetBytes(value))}')))";
}
