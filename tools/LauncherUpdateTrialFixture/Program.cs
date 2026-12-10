using System.Diagnostics;
using System.IO.Pipes;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using UeDtLauncher;
using UeDtLauncher.Gui;

// The published upload proof exercises local work preparation without running any network client.
if (Path.GetFileNameWithoutExtension(Environment.ProcessPath) is "ssh" or "scp") return 1;

if (args is ["--probe-protected-bundle-child", var bootstrap, var slotDirectory])
{
    // Change the override after this fixture's own native app host has already extracted.
    const string bundleVariable = "DOTNET_BUNDLE_EXTRACT_BASE_DIR";
    Environment.SetEnvironmentVariable(bundleVariable, slotDirectory);
    using var writes = LauncherSlotPaths.ProtectLauncherWrites();
    using var protection = LauncherSlotPaths.ProtectEnvironmentDirectories();
    var start = new ProcessStartInfo(bootstrap) { UseShellExecute = false, RedirectStandardOutput = true };
    LauncherSlotPaths.SnapshotChildEnvironment(start);
    if (start.Environment[bundleVariable] is not { } safe || LauncherSlotPaths.Find(safe) is not null)
        throw new IOException("The child bundle path was not redirected.");
    start.ArgumentList.Add("--build-info");
    using var child = Process.Start(start) ?? throw new IOException("Could not start the protected bootstrap probe.");
    Console.Write(await child.StandardOutput.ReadToEndAsync());
    await child.WaitForExitAsync();
    return child.ExitCode;
}

if (args is ["--crash-actor", var specification, var role])
    return await LauncherCrashActor.RunAsync(specification, role);
if (OperatingSystem.IsLinux() && args is ["--repeat-adoption-show", var settingsPath, var expectedInstall])
{
    var originalOutput = Console.Out;
    using var captured = new StringWriter();
    Console.SetOut(captured);
    try
    {
        for (var index = 0; index < 100; index++)
        {
            if (await UeDtLauncher.Program.MainAsync(["install-location", "show", "--config", settingsPath]) != 0 ||
                !captured.ToString().Contains(expectedInstall, StringComparison.Ordinal))
                throw new InvalidOperationException($"Install location read {index + 1} failed.");
            captured.GetStringBuilder().Clear();
        }
    }
    finally { Console.SetOut(originalOutput); }
    Console.WriteLine("100 verified CLI reads");
    return 0;
}
if (OperatingSystem.IsLinux() && args.Length > 2 && args[0] == "--kill-adoption-at")
{
    LinuxAdoptionStage.TestBoundary.Value = phase =>
    {
        if (phase != args[1]) return;
        using var process = Process.GetCurrentProcess();
        process.Kill();
    };
    return await UeDtLauncher.Program.MainAsync(args[2..]);
}
if (OperatingSystem.IsLinux() && args.Length > 4 && args[0] == "--change-adoption-before-save")
{
    var mode = args[1];
    var destination = args[2];
    LinuxAdoptionStage.TestBoundary.Value = phase =>
    {
        if (phase != "before-config-replace") return;
        if (mode == "payload")
            File.AppendAllText(Path.Combine(destination, "version.txt"), "operator data");
        else if (mode == "root")
        {
            var old = destination + "-relocated";
            Directory.Move(destination, old);
            Directory.CreateDirectory(destination);
            foreach (var path in Directory.EnumerateFileSystemEntries(old))
            {
                var moved = Path.Combine(destination, Path.GetFileName(path));
                if (Directory.Exists(path)) Directory.Move(path, moved);
                else File.Move(path, moved);
            }
        }
        else if (mode == "parent")
        {
            var parent = Path.GetDirectoryName(destination)!;
            Directory.Move(parent, parent + "-relocated");
            Directory.CreateDirectory(parent);
            Directory.Move(Path.Combine(parent + "-relocated", Path.GetFileName(destination)), destination);
        }
        else throw new ArgumentException("Unknown adoption race fixture.");
    };
    return await UeDtLauncher.Program.MainAsync(args[3..]);
}
if (OperatingSystem.IsLinux() && args.Length > 5 && args[0] == "--change-adoption-after-save")
{
    var mode = args[1];
    var installation = args[2];
    var configuration = args[3];
    LinuxAdoptionStage.TestBoundary.Value = phase =>
    {
        if (!OperatingSystem.IsLinux() || phase != "after-config-replace") return;
        using (var input = LinuxFileAccess.OpenRegularRead(configuration))
        using (var document = JsonDocument.Parse(input))
            if (document.RootElement.GetProperty("portableInstallLocations").ValueKind != JsonValueKind.Object)
                throw new InvalidOperationException("Expected the replaced configuration at the normal path.");
        File.AppendAllText(Path.Combine(installation, "version.txt"), "operator data");
        if (mode == "rollback-conflict")
        {
            File.Move(configuration, configuration + ".operator-retained");
            File.WriteAllText(configuration, "operator configuration");
        }
        else if (mode != "payload") throw new ArgumentException("Unknown adoption verification fixture.");
    };
    return await UeDtLauncher.Program.MainAsync(args[4..]);
}
if (OperatingSystem.IsLinux() && args.Length > 4 && args[0] == "--change-adoption-settings-artifact")
{
    var mode = args[1];
    var configuration = args[2];
    LinuxAdoptionStage.TestBoundary.Value = phase =>
    {
        if (!OperatingSystem.IsLinux() ||
            phase != (mode == "cleanup" ? "before-journal-cleanup" : "candidate-written")) return;
        var directory = PortableAdoptionJournal.ProtectedDirectory(configuration);
        var artifact = Directory.EnumerateFiles(directory, "settings-*").Single();
        if (mode == "candidate") File.AppendAllText(artifact, "\n ");
        else if (mode is "candidate-inode" or "cleanup")
        {
            var retained = artifact + ".operator-retained";
            File.Move(artifact, retained);
            using var source = LinuxFileAccess.OpenRegularRead(retained);
            using var destination = File.Open(artifact, FileMode.CreateNew);
            source.CopyTo(destination);
        }
        else throw new ArgumentException("Unknown adoption settings fixture.");
    };
    return await UeDtLauncher.Program.MainAsync(args[3..]);
}
if (args is ["--copy-update-doctor-command", var executable, var config])
{
    AppBuilder.Configure<Application>().UseHeadless(new()).SetupWithoutStarting();
    var window = new Window();
    var clipboard = window.Clipboard ?? throw new InvalidOperationException("The fixture clipboard is unavailable.");
    await MainWindow.CopySupportTextAsync(clipboard, new TextBlock(),
        LauncherUpdateStartup.BuildDoctorCommand(executable, config), "업데이트 진단 명령을");
    CliErrors.ConfigureRedirectedConsole();
    Console.WriteLine(await clipboard.TryGetTextAsync());
    return 0;
}
if (OperatingSystem.IsWindows() && args is ["--tray-log-clean", var logExecutable, var logConfig, var logMode, var confirmation])
{
    Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    AppBuilder.Configure<App>().UseHeadless(new()).SetupWithoutStarting();
    var frame = new DispatcherFrame();
    var proof = CheckTrayCleanupAsync();
    _ = proof.ContinueWith(_ => Dispatcher.UIThread.Post(() => frame.Continue = false), TaskScheduler.Default);
    Dispatcher.UIThread.PushFrame(frame);
    proof.GetAwaiter().GetResult();
    return 0;

    async Task CheckTrayCleanupAsync()
    {
        var window = new MainWindow(LauncherStartupOptions.Discover(["--config", logConfig]), null,
            new LauncherUiPreferences { HasSeenFirstRunGuide = true, KeepInTray = false }, startServices: false);
        window.Show();
        try
        {
            var cleanup = window.CleanLogsFromTrayAsync(logExecutable);
            await WaitFor(() => window.OwnedWindows.Any(item => item.Title == "로그 파일 정리"));
            var dialog = window.OwnedWindows.Single(item => item.Title == "로그 파일 정리");
            T Find<T>(string id) where T : Control => dialog.GetLogicalDescendants().OfType<T>()
                .Single(item => AutomationProperties.GetAutomationId(item) == id);
            var apply = Find<Button>("log-cleanup-confirm");
            if (apply.IsEnabled != (logMode != "unconfirmed"))
                throw new InvalidDataException($"Unexpected tray log cleanup preview for {logMode}.");
            if (apply.IsEnabled)
            {
                var saved = confirmation + ".fixture-retained";
                if (logMode == "stale") File.Move(confirmation, saved);
                try
                {
                    apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var result = Find<TextBlock>("log-cleanup-result");
                    await WaitFor(() => !string.IsNullOrEmpty(result.Text));
                    var expected = logMode == "stale" ? "OK removed=0 " : "OK removed=2 ";
                    if (!result.Text!.StartsWith(expected, StringComparison.Ordinal))
                        throw new InvalidDataException($"Unexpected tray cleanup result for {logMode}: {result.Text}");
                }
                finally { if (logMode == "stale") File.Move(saved, confirmation); }
            }
            dialog.Close();
            await cleanup.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally { window.Close(); }
    }

    static async Task WaitFor(Func<bool> ready)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!ready()) await Task.Delay(20, timeout.Token);
    }
}
var rejectAtStartup = Environment.GetEnvironmentVariable("UE_DT_TRIAL_FIXTURE_REJECT_ON_START") == "1";
if (!OperatingSystem.IsWindows() && !rejectAtStartup) return 2;
if (args.Contains("--build-info", StringComparer.Ordinal))
{
    var version = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
    if (Environment.GetEnvironmentVariable("UE_DT_TRIAL_FIXTURE_VERSION") is { } fixtureVersion)
        version = fixtureVersion + "+" + version.Split('+', 2)[1];
    var edition = Path.GetFileName(Environment.ProcessPath!).Contains(".Developer", StringComparison.Ordinal) ? "Developer" : "General";
    var platform = OperatingSystem.IsWindows() ? "windows-x64" : "linux-x64";
    Console.WriteLine(JsonSerializer.Serialize(new { version, edition, platform }));
    return 0;
}

// This test executable requires a private fixture preferences directory.
var preferences = Environment.GetEnvironmentVariable("UE_DT_UI_PREFERENCES_DIR");
if (preferences is null || !Path.IsPathFullyQualified(preferences)) return 2;
if (rejectAtStartup && args is ["--launcher-slot-session", "trial", var trial, ..] && Guid.TryParseExact(trial, "N", out _))
{
    File.WriteAllText(Path.Combine(preferences, "ci-trial-started"), trial);
    return 47;
}
using var process = Process.GetCurrentProcess();
var scope = Path.GetFullPath(preferences).ToUpperInvariant();
var binding = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{scope}\nGeneral\n{process.SessionId}")));
var production = "ue-dt-gui-" + binding[..32];
if (args.SequenceEqual(["--activate-existing"]))
{
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(4));
    using var existing = new NamedPipeClientStream(".", production, PipeDirection.InOut, PipeOptions.Asynchronous);
    try
    {
        await existing.ConnectAsync(deadline.Token);
        var acknowledgement = new byte[1];
        return await existing.ReadAsync(acknowledgement, deadline.Token) == 1 && acknowledgement[0] == 1 ? 0 : 1;
    }
    catch (Exception error) when (error is OperationCanceledException or IOException) { return 1; }
}
if (args.Length < 3 || args[0] != "--launcher-slot-session" || args[1] != "trial" ||
    !Guid.TryParseExact(args[2], "N", out _)) return 2;
using var pipe = new NamedPipeClientStream(".", "ue-dt-launcher-update-" + args[2],
    PipeDirection.InOut, PipeOptions.Asynchronous);
using var startup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
await pipe.ConnectAsync(startup.Token);
await pipe.WriteAsync(new byte[] { 1 }, startup.Token);
var grant = new byte[1];
if (await pipe.ReadAsync(grant, startup.Token) != 1 || grant[0] != 2) return 1;
var legacy = Environment.GetEnvironmentVariable("UE_DT_TRIAL_FIXTURE_LEGACY") == "1";
var name = legacy ? production : production + "-" + args[2];
using var locked = new FileStream(Path.Combine(preferences, name + ".lock"), FileMode.OpenOrCreate,
    FileAccess.ReadWrite, FileShare.None);
using var receiver = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
File.WriteAllText(Path.Combine(preferences, "trial-receiver.pid"), Environment.ProcessId.ToString());
if (Environment.GetEnvironmentVariable("UE_DT_TRIAL_FIXTURE_ACK_FAULT") is { } fault)
{
    var root = new DirectoryInfo(Path.GetDirectoryName(Environment.ProcessPath!)!).Parent!.Parent!;
    var statePath = Path.Combine(root.FullName, "launcher-update-state", "general.json");
    using var state = JsonDocument.Parse(File.ReadAllText(statePath));
    var health = Path.Combine(root.FullName, "launcher-update-state", args[2] + ".health");
    File.WriteAllText(health, JsonSerializer.Serialize(new
    {
        attempt = args[2], slot = state.RootElement.GetProperty("trial"), pid = Environment.ProcessId
    }));
    await pipe.WriteAsync(new byte[] { 3 }, startup.Token);
    if (await pipe.ReadAsync(grant, startup.Token) != 1 || grant[0] != 4) return 1;
    if (fault == "hold-before-window")
    {
        File.WriteAllText(Path.Combine(preferences, "trial-before-window.pid"), Environment.ProcessId.ToString());
        await Task.Delay(TimeSpan.FromSeconds(40));
        return 47;
    }
    if (fault == "exit-after-ack") await pipe.WriteAsync(new byte[] { 5 }, startup.Token);
    else
    {
        pipe.Dispose();
        await Task.Delay(TimeSpan.FromSeconds(8));
    }
    return 47;
}
// Simulate an unresponsive candidate after reserving its receiver. It exits independently.
await Task.Delay(TimeSpan.FromSeconds(80));
return 0;
