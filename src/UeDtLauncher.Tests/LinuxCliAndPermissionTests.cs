using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Xunit;

namespace UeDtLauncher.Tests;

public sealed class LinuxCliAndPermissionTests
{
    [Fact]
    public void EmbeddedLinuxCliScript_IsPresentWithLfLineEndings()
    {
        var bytes = Program.ReadEmbeddedLinuxCliScript();
        var text = Encoding.UTF8.GetString(bytes);
        Assert.StartsWith("#!/usr/bin/env python3\n# UE-DT-LAUNCHER-CLI-MANAGED\n", text);
        Assert.DoesNotContain("\r\n", text);
        Assert.Contains("def cmd_update", text);
        Assert.Contains("def cmd_disk_status", text);
        Assert.Contains("def cmd_uninstall", text);
        Assert.Contains("def cmd_enroll_finish", text);
        Assert.Contains("def cmd_enroll_retry", text);
    }

    [Fact]
    public void LinuxInstallCli_DoesNotOverwriteForeignFile_ButUpdatesManagedFile()
    {
        if (!OperatingSystem.IsLinux()) return;

        var home = Path.Combine(Path.GetTempPath(), "uedt-cli-guard-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(home, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            var binDir = Path.Combine(home, "bin");
            Directory.CreateDirectory(binDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var target = Path.Combine(binDir, "uedt-linux");

            // 1. Foreign/custom script must NOT be overwritten
            var foreignContent = "#!/bin/sh\necho custom-user-script\n";
            File.WriteAllText(target, foreignContent);
            File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var autoExit = Program.InstallLinuxCli(null, null, homeOverride: home, autoInstall: true);
            Assert.Equal(0, autoExit);
            Assert.Equal(foreignContent, File.ReadAllText(target));

            var explicitExit = Program.InstallLinuxCli(null, null, homeOverride: home, autoInstall: false);
            Assert.Equal(4, explicitExit);
            Assert.Equal(foreignContent, File.ReadAllText(target));

            // 2. Older managed script IS safely updated
            File.WriteAllText(target, "#!/usr/bin/env python3\n# UE-DT-LAUNCHER-CLI-MANAGED\n# old version\n");
            var updateExit = Program.InstallLinuxCli(null, null, homeOverride: home, autoInstall: true);
            Assert.Equal(0, updateExit);
            Assert.Equal(Encoding.UTF8.GetString(Program.ReadEmbeddedLinuxCliScript()), File.ReadAllText(target));
            AssertPrivateExecFile(target);
        }
        finally
        {
            if (Directory.Exists(home)) Directory.Delete(home, recursive: true);
        }
    }

    [Fact]
    public void InstallCliHelp_ReturnsZero()
    {
        var stdout = new StringWriter();
        var previous = Console.Out;
        Console.SetOut(stdout);
        try
        {
            var exit = Program.RunInstallCli(["--help"]);
            Assert.Equal(0, exit);
            Assert.Contains("install-cli", stdout.ToString());
        }
        finally
        {
            Console.SetOut(previous);
        }
    }

    [Fact]
    public async Task LinuxPrivatePermissions_BackupOperationsAndDetachedWork_ArePrivateUnderUmask0002()
    {
        if (!OperatingSystem.IsLinux()) return;

        var temp = Path.Combine(Path.GetTempPath(), "uedt-perm-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var previousUmask = SetUmask(0x002); // 0002
        try
        {
            // 1. BackupManager
            var backupBase = Path.Combine(temp, "backups");
            var backupRoot = BackupManager.CreateBackupRoot(backupBase);
            AssertPrivateDir(backupRoot);
            var manifest = Path.Combine(temp, "manifest.json");
            var state = Path.Combine(temp, "state.json");
            await File.WriteAllTextAsync(manifest, "{}");
            await File.WriteAllTextAsync(state, "{}");
            await BackupManager.WriteBackupMetadataAsync(backupRoot, new BackupInfo { PreviousVersion = "1.0.0", NewVersion = "1.1.0" },
                manifest, state, includeInventoryDigest: true);
            var metaDir = Path.Combine(backupRoot, BackupManager.MetaDirName);
            AssertPrivateDir(metaDir);
            AssertPrivateFile(Path.Combine(metaDir, "backup-info.json"));
            AssertPrivateFile(Path.Combine(metaDir, "installed-manifest.json"));
            AssertPrivateFile(Path.Combine(metaDir, "install-state.json"));
            AssertPrivateFile(Path.Combine(metaDir, "rollback-inventory.json"));

            // 2. LauncherOperations
            var opsDir = Path.Combine(temp, "ops");
            var registry = new OperationRegistry(opsDir);
            var peer = new RuntimeIdentity(1, "c1", "/bin/test", "user", "session", false);
            var opId = Guid.NewGuid().ToString("N");
            using (var handle = registry.Begin(opId, peer, null))
            {
                AssertPrivateDir(opsDir);
                AssertPrivateFile(Path.Combine(opsDir, "registry-index.lock"));
                AssertPrivateFile(Path.Combine(opsDir, opId + ".json"));
                AssertPrivateFile(Path.Combine(opsDir, opId + ".json.write.lock"));
                AssertPrivateFile(Path.Combine(opsDir, opId + ".json.active.lock"));
            }

            // 3. DetachedInstallRecovery (SimpleInstallLayout.BeginDetachedWork)
            var stateDir = Path.Combine(temp, "simple-state");
            var workDir = Path.Combine(stateDir, "work", Guid.NewGuid().ToString("N"));
            var layout = new SimpleInstallLayout(Path.Combine(temp, "app"), "gen-1", stateDir);
            var selection = new ReleaseSelection("proj", "prod", "stable", "linux-x64", "1.0.0");
            var doc = new ManifestDocument(new LauncherManifest(), "{}", true, "{\"signature\":\"test\"}");
            layout.BeginDetachedWork(workDir, Path.GetFileName(workDir), selection, doc);
            AssertPrivateDir(workDir);
            AssertPrivateFile(Path.Combine(workDir, "preparation-owner.json"));
            AssertPrivateFile(Path.Combine(workDir, "preparation-manifest.json"));
            AssertPrivateFile(Path.Combine(workDir, "preparation-manifest.sig"));
            AssertPrivateFile(Path.Combine(workDir, "preparation.json"));
        }
        finally
        {
            SetUmask(previousUmask);
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public void LinuxOpenDirectory_GroupWritableDirectory_ReportsActualPathAndChmodCommand()
    {
        if (!OperatingSystem.IsLinux()) return;

        var temp = Path.Combine(Path.GetTempPath(), "uedt-boundary-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            var groupWritable = Path.Combine(temp, "shared-dir");
            Directory.CreateDirectory(groupWritable);
            File.SetUnixFileMode(groupWritable,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            var childFile = Path.Combine(groupWritable, "launcher.config.json");
            File.WriteAllText(childFile, "{}");
            File.SetUnixFileMode(childFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);

            var error = Assert.Throws<LogFileCleanup.BoundaryException>(() => LogFileCleanup.ReadUninstallFile(childFile));
            Assert.Contains(groupWritable, error.Message);
            Assert.Contains("0775", error.Message);
            Assert.Contains("chmod g-w --", error.Message);
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public void LinuxEnsureReceiptDirectory_CreatesPrivateSubfolder()
    {
        if (!OperatingSystem.IsLinux()) return;

        var home = Path.Combine(Path.GetTempPath(), "uedt-home-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(home, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            var receiptRoot = Path.Combine(home, ".uedt-uninstall");
            LogFileCleanup.EnsureLinuxReceiptDirectory(home, receiptRoot);
            Assert.True(Directory.Exists(receiptRoot));
            AssertPrivateDir(receiptRoot);
        }
        finally
        {
            if (Directory.Exists(home)) Directory.Delete(home, recursive: true);
        }
    }

    [SupportedOSPlatform("linux")]
    private static void AssertPrivateDir(string path)
    {
        var mode = (uint)File.GetUnixFileMode(path) & 0x1ff;
        Assert.Equal(0x1c0u, mode); // 0700
    }

    [SupportedOSPlatform("linux")]
    private static void AssertPrivateFile(string path)
    {
        var mode = (uint)File.GetUnixFileMode(path) & 0x1ff;
        Assert.Equal(0x180u, mode); // 0600
    }

    [SupportedOSPlatform("linux")]
    private static void AssertPrivateExecFile(string path)
    {
        var mode = (uint)File.GetUnixFileMode(path) & 0x1ff;
        Assert.Equal(0x1c0u, mode); // 0700
    }

    [DllImport("libc", EntryPoint = "umask")]
    private static extern uint SetUmask(uint mask);
}
