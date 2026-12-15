using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using Avalonia;
using UeDtLauncher.Gui;

namespace UeDtLauncher;

public static partial class Program
{
    private static TextWriter? _machineStdout;
    private static bool _powerShellLineOutput;

    // The handler that emits the document knows its format. Help and error text
    // stay on the normal writers even when the requested command usually emits JSON.
    internal static TextWriter MachineStdout(TextWriter? writer = null)
    {
        var stdout = Console.Out;
        return writer is null || ReferenceEquals(writer, stdout) ? _machineStdout ?? stdout : writer;
    }

    private static TextWriter DocumentProgress => _powerShellLineOutput ? Console.Error : Console.Out;

    private static readonly string[] KnownSubcommands =
    {
        "run", "service", "rollback", "runtime", "upload", "publish-package", "prepare-package", "pack", "generate-manifest", "update-catalog", "release-metadata", "import-install",
        "list", "status", "list-releases", "generate-nginx-acl", "sign-manifest", "generate-signing-key", "sample-config", "publish-release",
        "doctor", "diagnostics", "agent", "credential", "enroll", "shortcuts", "operation", "scheduled-check", "install-location", "installed-apps", "uninstall", "update-check", "log", "install-cli"
    };

    [STAThread]
    public static int Main(string[] args)
    {
        using var slotProtection = LauncherSlotPaths.ProtectLauncherWrites();
        using var environmentProtection = IsReadOnlyUninstall(args) ? null : LauncherSlotPaths.ProtectEnvironmentDirectories();
        // Runtime protocol pipes are never attached to a terminal or routed through GUI/CLI initialization.
        if (args.SequenceEqual(new[] { "runtime-host", "--capability-probe" }))
        { CliErrors.ConfigureRedirectedConsole(); return RuntimeHost.RunProbe(); }
        if (args.SequenceEqual(new[] { "runtime-host" }))
        { CliErrors.ConfigureRedirectedConsole(); return RuntimeHost.RunSessionAsync().GetAwaiter().GetResult(); }

        if (args.Length > 0 && args[0] == "--portable-install-info")
            return ReadPortableInstallInfo(args);
        if (OperatingSystem.IsWindows() && args.Length > 0 && args[0] == LauncherUpdateStartup.AutoApplyCommand)
            return LauncherUpdateStartup.RestartAfterExit(args);
        if (OperatingSystem.IsWindows() && args.Length > 0 && args[0] == LauncherUpdateStartup.RecoveryRestartCommand)
            return LauncherUpdateStartup.RestartRecoveryAfterExit(args);
        if (OperatingSystem.IsWindows() && PortableUninstall.TryRunWorker(args, out var uninstallExit))
            return uninstallExit;

        try { return RunEntry(ref args); }
        finally
        {
            _machineStdout = null;
            _powerShellLineOutput = false;
            LauncherUpdateStartup.ReleaseSession();
        }
    }

    internal static bool IsReadOnlyUninstall(string[] args)
    {
        if (OperatingSystem.IsWindows() && args.FirstOrDefault()?.Equals("--powershell", StringComparison.OrdinalIgnoreCase) == true)
            args = args[1..];
        if (Has(args, "--uninstall-ui")) return false;
        var cli = CliArgs(args, Has(args, "--cli"));
        return cli.FirstOrDefault()?.Equals("uninstall", StringComparison.OrdinalIgnoreCase) == true &&
            Has(cli, "--plan") && !Has(args, "--gui");
    }

    internal static bool TryParseUninstallUiArgs(string[] args, out string? config, out string? launcher, out string? error)
    {
        config = null;
        launcher = null;
        error = null;
        if (!Has(args, "--uninstall-ui")) return false;
        if (!OperatingSystem.IsWindows())
        {
            error = "--uninstall-ui는 Windows에서만 사용할 수 있습니다.";
            return true;
        }
        var seenFlag = false;
        for (var i = 0; i < args.Length; i++)
        {
            var token = args[i];
            if (token.Equals("--uninstall-ui", StringComparison.OrdinalIgnoreCase))
            {
                if (seenFlag) { error = "--uninstall-ui 옵션이 중복되었습니다."; return true; }
                seenFlag = true;
            }
            else if (token.Equals("--config", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]) || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                { error = "--config 값을 확인하세요."; return true; }
                config = args[++i];
            }
            else if (token.Equals("--launcher", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]) || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                { error = "--launcher 값을 확인하세요."; return true; }
                launcher = args[++i];
            }
            else
            {
                error = $"--uninstall-ui는 다른 명령이나 옵션과 함께 사용할 수 없습니다. ({token})";
                return true;
            }
        }
        return true;
    }

    private static int RunEntry(ref string[] args)
    {
        var powershell = OperatingSystem.IsWindows() && args.Length > 1 &&
            args[0].Equals("--powershell", StringComparison.OrdinalIgnoreCase) &&
            !LauncherUpdateStartup.WantsGui(args[1..]) && args[1] != "runtime-host";
        if (powershell) args = args[1..];
        if (TryParseUninstallUiArgs(args, out var uninstallUiConfig, out var uninstallUiLauncher, out var uninstallUiError))
        {
            if (uninstallUiError is not null)
            {
                if (OperatingSystem.IsWindows()) AttachParentConsole();
                Console.Error.WriteLine(uninstallUiError);
                return 2;
            }
            if (OperatingSystem.IsWindows())
            {
                var standaloneArgs = args;
                return BuildAvaloniaApp()
                    .AfterSetup(builder =>
                    {
                        var app = (App)builder.Instance!;
                        app.UninstallStandalone = true;
                        app.UninstallStandaloneArgs = standaloneArgs;
                    })
                    .StartWithClassicDesktopLifetime(GuiArgs(args));
            }
            return 2;
        }
        // Attach before delegation so the fixed entry point preserves the caller's redirected streams.
        if (!LauncherUpdateStartup.WantsGui(args))
        {
            if (OperatingSystem.IsWindows())
            {
                AttachParentConsole();
                _powerShellLineOutput = powershell && CliErrors.RedirectedStandardHandle(-11) != IntPtr.Zero;
                _machineStdout = CliErrors.ConfigureWindowsCliRedirectedConsole(powershell);
                CliErrors.ConfigureWindowsConsole();
            }
            else CliErrors.ConfigureRedirectedConsole();
        }
        if (!StartsGui(args) && CliArgs(args, Has(args, "--cli")) is ["update-check", .. var updateCheck])
            return RunUpdateCheckAsync(updateCheck).GetAwaiter().GetResult();
        if (!StartsGui(args) && CliArgs(args, Has(args, "--cli")) is ["launcher-update", .. var recovery])
        {
            var recoveryResult = OperatingSystem.IsWindows()
                ? LauncherUpdateStartup.RunLegacyRecoveryAsync(recovery).GetAwaiter().GetResult()
                : (2, "launcher-update는 Windows 런처에서만 사용할 수 있습니다.");
            var output = MachineStdout();
            output.WriteLine(recoveryResult.Item2);
            output.Flush();
            return recoveryResult.Item1;
        }
        if (!StartsGui(args) && CliArgs(args, Has(args, "--cli")) is ["install-cli", .. var installCliArgs])
            return RunInstallCli(installCliArgs);
        if (!StartsGui(args) && CliArgs(args, Has(args, "--cli")) is ["log", .. var clean])
            return RunLogCleanupAsync(clean).GetAwaiter().GetResult();
        if (!StartsGui(args) && !Has(args, "--gui") && CliArgs(args, Has(args, "--cli")) is [var uninstall, .. var removalArgs] &&
            uninstall.Equals("uninstall", StringComparison.OrdinalIgnoreCase))
            return RunUninstall(removalArgs);
        if (!StartsGui(args) && !Has(args, "--gui") &&
            CliArgs(args, Has(args, "--cli")) is [var inventoryCommand, .. var inventoryArgs] &&
            inventoryCommand.Equals("installed-apps", StringComparison.OrdinalIgnoreCase))
        {
            try { return RunInstalledApps(inventoryArgs); }
            finally { Console.Out.Flush(); Console.Error.Flush(); }
        }
        try
        {
            if (LauncherUpdateStartup.TryEnter(ref args, out var updateExit, powershell)) return updateExit;
        }
        catch (PortableConfigurationReadTimeoutException error)
        {
            CliErrors.Write(Console.Error, error, multiline: OperatingSystem.IsLinux());
            return 1;
        }
        catch (LauncherConfigActivationException ex) when (OperatingSystem.IsWindows())
        {
            return ShowWindowsStartupFailure(ex, null);
        }
        if (args.FirstOrDefault() == "--active-launcher-path")
        {
            Console.Error.WriteLine("확인된 활성 런처를 찾지 못했습니다. --active-launcher-path [--config <설정>]을 사용하세요.");
            return 1;
        }
        if (!StartsGui(args) && CliArgs(args, Has(args, "--cli")) is ["doctor", .. var doctor] &&
            Has(doctor, "--update-folder"))
        {
            // The folder-only doctor never writes crash reports or an update receipt.
            try { return RunUpdateFolderDoctor(doctor); }
            catch (Exception error) when (LauncherUpdateStartup.Expected(error))
            {
                CliErrors.Write(Console.Error, error);
                return error is CliArgumentException usage ? usage.ExitCode : 1;
            }
            finally { Console.Out.Flush(); Console.Error.Flush(); }
        }
        if (args is ["--site-verify" or "--site-check-input", .. var site])
            return VerifyPortableSiteAsync(site, verify: args[0] == "--site-verify").GetAwaiter().GetResult();
        var wantsGui = Has(args, "--gui");
        var wantsCli = Has(args, "--cli");
        var isGui = StartsGui(args);
        CrashReporter.Install(LauncherUpdateStartup.CrashLogDirectory(LauncherUpdateStartup.BaseDirectory));
        if (args.SequenceEqual(new[] { "--build-info" }))
        {
            MachineStdout().WriteLine(JsonSerializer.Serialize(new { version=LauncherBuildInfo.Version, edition=LauncherBuildInfo.Edition.ToString(), platform=LauncherBuildInfo.Platform },JsonFiles.Options));
            return 0;
        }
        if (args.Length == 1 && args[0].Equals("--version", StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine(LauncherBuildInfo.Version);
            return 0;
        }
        if (wantsGui && wantsCli)
        {
            Console.Error.WriteLine("--gui and --cli cannot be used together.");
            return 2;
        }

        var diagnosticCommand = !isGui && CliArgs(args, wantsCli).FirstOrDefault() is "doctor" or "diagnostics" or "scheduled-check" or "operation";
        if (File.Exists(Path.Combine(LauncherUpdateStartup.BaseDirectory, "self-update-pending.json")))
            Console.Error.WriteLine(LauncherBuildInfo.UpdateNotice);

        if (isGui)
        {
            // Headless guard: no graphical display available on Linux.
            if (GuiUnavailable(OperatingSystem.IsLinux(), Environment.GetEnvironmentVariable("DISPLAY"), Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")))
            {
                Console.Error.WriteLine("No graphical display detected (DISPLAY/WAYLAND_DISPLAY are not set).");
                Console.Error.WriteLine("The GUI requires an X11 or Wayland desktop. On a headless server, run the launcher in CLI mode instead:");
                Console.Error.WriteLine("  UeDtLauncher --cli --config launcher.config.json");
                Console.Error.WriteLine("  UeDtLauncher run --config launcher.config.json");
                Console.Error.WriteLine("  UeDtLauncher service --config launcher.config.json");
                return 1;
            }

            try
            {
                var isTrial = LauncherUpdateStartup.IsTrial;
                var startup = OperatingSystem.IsWindows() ? DiscoverStartup(args) : null;
                using var instance = isTrial ? null :
                    LauncherGuiInstance.AcquireOrActivate(LauncherUiPreferences.DefaultPath, LauncherBuildInfo.Edition,
                        startup?.ConfigPath, startup is not null);
                if (!isTrial && instance is null) return 0;
                if (OperatingSystem.IsWindows() && !isTrial)
                    _ = Task.Run(() => { if (OperatingSystem.IsWindows()) PortableUninstall.CleanStaleHelpers(); });
                var executableName = Path.GetFileName(Environment.ProcessPath);
                if (OperatingSystem.IsWindows() && executableName is ("UeDtLauncher.exe" or "UeDtLauncher.Developer.exe") &&
                    LauncherSlotPaths.Find(LauncherUpdateStartup.BaseDirectory) is null)
                    WindowsIntegration.CleanInterruptedLauncherShortcuts(LauncherUpdateStartup.BaseDirectory, executableName);
                return BuildAvaloniaApp()
                    .AfterSetup(builder => ((App)builder.Instance!).GuiInstance = instance)
                    .StartWithClassicDesktopLifetime(GuiArgs(args));
            }
            catch (Exception ex) when (LauncherUpdateStartup.IsTrial)
            {
                CrashReporter.Report(ex, "launcher-update-trial");
                return 1;
            }
            catch (Exception ex) when (OperatingSystem.IsWindows())
            {
                return ShowWindowsStartupFailure(ex, args);
            }
            catch (Exception ex) when (OperatingSystem.IsLinux())
            {
                var supportId = CliErrors.Write(Console.Error, ex, Has(args, "--error-details"));
                CrashReporter.Report(ex, "gui-startup:" + supportId);
                Console.Error.WriteLine("A display was detected but GUI initialization failed (likely no usable display server or missing fonts).");
                Console.Error.WriteLine("Install CJK fonts (e.g. 'sudo dnf install -y google-noto-sans-cjk-fonts' or 'sudo apt install fonts-noto-cjk'), or run in CLI mode:");
                Console.Error.WriteLine("  UeDtLauncher --cli --config launcher.config.json");
                Console.Error.WriteLine("  UeDtLauncher run --config launcher.config.json");
                Console.Error.WriteLine("  UeDtLauncher service --config launcher.config.json");
                return 1;
            }
        }

        var result = MainAsync(CliArgs(args, wantsCli)).GetAwaiter().GetResult();
        if (powershell)
        {
            Console.Out.Flush();
            Console.Error.Flush();
        }
        if (result == 0 && OperatingSystem.IsLinux() && StartsClientRun(args))
        {
            LauncherUpdateStartup.StageAsync(CancellationToken.None).GetAwaiter().GetResult();
            TryAutoInstallLinuxCliFromRun(args);
        }
        return result;
    }

    internal static bool StartsClientRun(string[] args)
    {
        var cli = CliArgs(args, Has(args, "--cli"));
        return cli.FirstOrDefault()?.Equals("run", StringComparison.OrdinalIgnoreCase) == true &&
            !Has(args, "--help") && !Has(args, "-h") && !Has(args, "--gui");
    }

    internal static string ClientConfigPath(string[] args) =>
        Get(CliArgs(args, Has(args, "--cli")), "--config") ?? LauncherSlotPaths.Default("launcher.config.json");

    internal static bool RequestsActiveLauncherPath(string[] args) =>
        args is ["--active-launcher-path"] ||
        args is ["--active-launcher-path", "--config", var path] && !string.IsNullOrWhiteSpace(path) &&
        !path.StartsWith("--", StringComparison.Ordinal);

    internal static string? SlotQuery(string[] args)
    {
        if (StartsGui(args) || Has(args, "--gui") || Has(args, "--help") || Has(args, "-h")) return null;
        var cli = CliArgs(args, Has(args, "--cli"));
        return cli.FirstOrDefault()?.ToLowerInvariant() switch
        {
            "status" => "status",
            "list" => "list",
            "doctor" when !Has(cli, "--update-folder") => "doctor",
            "install-location" when cli.ElementAtOrDefault(1) == "show" => "install-location",
            _ => null
        };
    }

    // Returns true when running on Linux with neither X11 (DISPLAY) nor Wayland (WAYLAND_DISPLAY) available.
    internal static bool GuiUnavailable(bool isLinux, string? display, string? wayland)
        => isLinux && string.IsNullOrWhiteSpace(display) && string.IsNullOrWhiteSpace(wayland);

    internal static bool StartsGui(string[] args)
        => !(Has(args, "--gui") && Has(args, "--cli")) &&
           (Has(args, "--gui") || (!Has(args, "--cli") && (args.Length == 0 ||
               args[0].Equals("gui", StringComparison.OrdinalIgnoreCase) || StartsShortcutGui(args))));

    internal static string? GetOptionValue(string[] args, string option) => Get(args, option);

    internal static bool StartsShortcutGui(string[] args) =>
        OperatingSystem.IsWindows() && args.Length == 3 &&
        args[0].Equals(WindowsIntegration.ShortcutGuiCommand, StringComparison.OrdinalIgnoreCase) &&
        args[1].Equals("--config", StringComparison.OrdinalIgnoreCase) &&
        !string.IsNullOrWhiteSpace(args[2]) && !args[2].StartsWith("--", StringComparison.Ordinal);

    // Strip a leading "gui" token and any "--gui" token before handing args to Avalonia.
    internal static string[] GuiArgs(string[] args)
    {
        IEnumerable<string> rest = args;
        if (StartsShortcutGui(args) || args.Length > 0 && string.Equals(args[0], "gui", StringComparison.OrdinalIgnoreCase))
        {
            rest = args.Skip(1);
        }

        return rest.Where(arg => !string.Equals(arg, "--gui", StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    // Map CLI invocation to a subcommand. When --cli is used, default to the "run" client update
    // unless the remaining args already start with a known subcommand.
    internal static string[] CliArgs(string[] args, bool wantsCli)
    {
        if (!wantsCli) return args;

        var rest = args.Where(arg => !string.Equals(arg, "--cli", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (rest.Length > 0 && (KnownSubcommands.Contains(rest[0], StringComparer.OrdinalIgnoreCase) ||
            OperatingSystem.IsLinux() && (rest[0].Equals("--help", StringComparison.OrdinalIgnoreCase) ||
                rest[0].Equals("-h", StringComparison.OrdinalIgnoreCase))))
        {
            return rest;
        }

        return new[] { "run" }.Concat(rest).ToArray();
    }

    [SupportedOSPlatform("windows")]
    private static void AttachParentConsole()
    {
        // AttachConsole can initialize the standard-handle table. Preserve actual inherited file/pipe redirections.
        var redirected = new[] { -10, -11, -12 }.Select(id => (Id: id, Handle: CliErrors.RedirectedStandardHandle(id))).ToArray();
        try
        {
            AttachConsole(ATTACH_PARENT_PROCESS);
            foreach (var item in redirected)
                if (item.Handle != IntPtr.Zero) SetStdHandle(item.Id, item.Handle);
        }
        catch { /* no parent console (e.g. double-clicked) — ignore */ }
    }

    private const int ATTACH_PARENT_PROCESS = -1;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetStdHandle(int id, IntPtr handle);

    public static AppBuilder BuildAvaloniaApp()
    {
        return AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
    }

    internal static async Task<int> MainAsync(string[] args)
    {
        try
        {
            CliArguments.Validate(args, ValueOptions);
            var command = args.FirstOrDefault()?.ToLowerInvariant() ?? "run";
            if (Has(args, "--help") || Has(args, "-h"))
            {
                if (!(OperatingSystem.IsLinux() || command is "list" or "status" or "install-location" or "installed-apps" or "pack") ||
                    !PrintCommandHelp(command, Console.Out)) PrintHelp();
                return 0;
            }
            CheckExplicitWritePaths(command, args);
            if (OperatingSystem.IsLinux() && (command is "run" or "enroll" ||
                command == "credential" && args.Skip(1).FirstOrDefault() == "keygen"))
                LinuxCredentialDirectories.Confirm.Value = ConfirmCredentialDirectories;

            return command switch
            {
                "upload" => await UploadAsync(args.Skip(1).ToArray()),
                "publish-package" => await PublishPackageAsync(args.Skip(1).ToArray()),
                "prepare-package" => await PackageInputException.RunAsync(PackageInputPath(args, "--source"),
                    () => PreparePackageAsync(args[1..])),
                "pack" => await PackAsync(args[1..]),
                "release-metadata" => await PackageInputException.RunAsync(PackageInputPath(args, "--zip"),
                    () => GenerateSidecarAsync(args[1..])),
                "import-install" => await ImportInstallAsync(args.Skip(1).ToArray()),
                "run" => await RunLauncherAsync(args.Skip(1).ToArray()),
                "operation" => await RunOperationAsync(args.Skip(1).ToArray()),
                "scheduled-check" => await RunScheduledCheckAsync(args.Skip(1).ToArray()),
                "install-location" => await RunInstallLocationAsync(args[1..]),
                "installed-apps" => RunInstalledApps(args[1..]),
                "runtime" => await RunRuntimeCommandAsync(args.Skip(1).ToArray()),
                "service" => await RunServiceAsync(args.Skip(1).ToArray()),
                "rollback" => await RollbackAsync(args.Skip(1).ToArray()),
                "generate-manifest" => await GenerateManifestAsync(args.Skip(1).ToArray()),
                "update-catalog" => await UpdateCatalogAsync(args.Skip(1).ToArray()),
                "list-releases" => await ListReleasesAsync(args.Skip(1).ToArray()),
                "list" or "status" => await QueryClientAsync(command, args[1..]),
                "generate-nginx-acl" => await GenerateNginxAclAsync(args.Skip(1).ToArray()),
                "sample-config" => await WriteSampleConfigAsync(args.Skip(1).ToArray()),
                "enroll" => await RunEnrollmentAsync(args.Skip(1).ToArray()),
                "shortcuts" => CreateShortcuts(args.Skip(1).ToArray()),
                "sign-manifest" => await SignManifestAsync(args.Skip(1).ToArray()),
                "agent" => await RunAgentClientAsync(args.Skip(1).ToArray()),
                "credential" => RunCredentialCommand(args.Skip(1).ToArray()),
                "publish-release" => await PublishReleaseAsync(args.Skip(1).ToArray()),
                "generate-signing-key" => await GenerateSigningKeyAsync(args.Skip(1).ToArray()),
                "doctor" => await RunDoctorAsync(args.Skip(1).ToArray()),
                "diagnostics" => await RunDiagnosticsAsync(args.Skip(1).ToArray()),
                _ => UnknownCommand()
            };
        }
        catch (CliArgumentException ex)
        {
            var supportId = CliErrors.Write(Console.Error, ex, Has(args, "--error-details"), multiline: OperatingSystem.IsLinux());
            CrashReporter.Report(ex, "cli-arguments:" + supportId);
            return ex.ExitCode;
        }
        catch (RuntimeLaunchFailedException ex)
        {
            Console.Error.WriteLine(ex.FormatResult());
            return 1;
        }
        catch (Exception ex)
        {
            var supportId = CliErrors.Write(Console.Error, ex, Has(args, "--error-details"), multiline: OperatingSystem.IsLinux());
            CrashReporter.Report(ex, "cli-command:" + supportId);
            return ex is PackageInputException package ? package.ExitCode : 1;
        }
    }

    private static bool ConfirmCredentialDirectories(IReadOnlyList<string> directories)
    {
        if (Console.IsInputRedirected) return false;
        try
        {
            // The install guide captures stderr for its support log while stdin stays on the terminal.
            using var terminal = Console.IsErrorRedirected
                ? new StreamWriter(new FileStream("/proc/self/fd/0", FileMode.Open, FileAccess.Write)) : null;
            var output = terminal ?? Console.Error;
            foreach (var directory in directories) output.WriteLine(directory);
            output.WriteLine("다른 계정이 인증키를 바꿔치기하지 못하도록 그룹·기타 쓰기 권한을 제거합니다.");
            output.Write("계속하려면 y를 입력하세요: ");
            output.Flush();
            return string.Equals(Console.ReadLine()?.Trim(), "y", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    private static void CheckExplicitWritePaths(string command, string[] args)
    {
        foreach (var option in new[] { "--output", "--public-out" })
            if (Get(args, option) is { } path) LauncherSlotPaths.Writable(path);
        foreach (var option in new[] { "--output-dir", "--destination-root", "--server-root", "--resume", "--cache" })
            if (Get(args, option) is { } path) LauncherSlotPaths.WritableTree(path);

        if (command == "generate-signing-key")
        {
            if (Get(args, "--private-key") is { } privateKey) LauncherSlotPaths.Writable(privateKey);
            if (Get(args, "--public-key") is { } publicKey) LauncherSlotPaths.Writable(publicKey);
        }
        if (command == "update-catalog" && Get(args, "--catalog") is { } catalog) LauncherSlotPaths.Writable(catalog);
        if (command == "enroll" && string.Equals(args.ElementAtOrDefault(1), "reset", StringComparison.OrdinalIgnoreCase) &&
            Get(args, "--session") is { } session)
            LauncherSlotPaths.Writable(session);
    }

}
