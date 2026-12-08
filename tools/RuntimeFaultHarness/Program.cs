using System.Text.Json;
using System.Diagnostics;
using UeDtLauncher;

// Test-only executable, deliberately absent from solution/installer/release publish graphs.
if (args.FirstOrDefault() == "runtime-data-smoke") { await RuntimeDataSmoke.RunAsync(args.Skip(1).ToArray()); return; }
if (args.FirstOrDefault() == "runtime-data-payload") { RuntimeDataSmoke.Payload(args); return; }
if (args is ["launch-observation-payload"])
{
    Thread.Sleep(800);
    return;
}
if (args is ["launch-observation-payload", var finished])
{
    Thread.Sleep(1600);
    File.WriteAllText(finished, "finished");
    return;
}
if (args is ["launch-deadline-payload", var schedule])
{
    if (!SpinWait.SpinUntil(() => File.Exists(schedule), TimeSpan.FromSeconds(10)))
        throw new TimeoutException("The fixture did not publish its exit schedule.");
    WaitUntil(long.Parse(File.ReadAllText(schedule), System.Globalization.CultureInfo.InvariantCulture));
    Environment.Exit(0);
}
if (args is ["launch-observation-host", var marker])
{
    var writes = 0;
    RuntimeStatePersistence.Boundary.Value = (_, point) =>
    {
        if (point != "write" || Interlocked.Increment(ref writes) != 2) return;
        if (!SpinWait.SpinUntil(() => File.Exists(marker), TimeSpan.FromSeconds(15)))
            throw new TimeoutException("Payload did not reach its completion marker.");
        Thread.Sleep(500);
    };
    Environment.ExitCode = await RuntimeHost.RunSessionAsync();
    return;
}
if (args is ["launch-observation-delay"])
{
    var observedAlive = false;
    var request = new RuntimeHostRequest(Environment.ProcessPath!, Directory.GetCurrentDirectory(), ["launch-observation-payload"]);
    var result = NativeProcessFamily.Run(request, _ => Thread.Sleep(2400), TimeSpan.FromMilliseconds(450), _ => observedAlive = true);
    if (observedAlive || !result.ExitObservationLate || result.RootExitCode != 0)
        throw new InvalidOperationException("A family already gone at a delayed observation cannot be called alive or classified as an early exit.");
    var firstSample = true;
    var staleSample = NativeProcessFamily.Run(request, _ => { }, TimeSpan.FromSeconds(2), _ => observedAlive = true,
        afterLiveSample: () =>
        {
            if (!firstSample) return;
            firstSample = false;
            Thread.Sleep(2800);
        });
    if (firstSample || observedAlive || staleSample.GraceSurvived || !staleSample.ExitObservationLate)
        throw new InvalidOperationException("Delay after an early live query cannot make its sample qualify as a grace survivor.");

    VerifyDeadlineSample();
    await VerifyCompletedLaunchAsync();
    return;
}
var root=Path.GetFullPath(args[0]); var operation=args[1]; var boundary=args[2];
Directory.CreateDirectory(root);
var configPath=Path.Combine(root,"config.json");
var config=new LauncherConfig { ProjectId="demo",InstallDir=Path.Combine(root,"app"),StateRootDir=Path.Combine(root,"state"),LogDir=Path.Combine(root,"logs") };
await JsonFiles.WriteAsync(configPath,config); LauncherPaths.ResolveInPlace(config,configPath);
Directory.CreateDirectory(config.InstallDir); File.WriteAllText(Path.Combine(config.InstallDir,"game"),"fixture");
var actor=RuntimeIdentities.Current();
RuntimeStore.Write(config,new() { InstallationId=RuntimeStore.InstallationId(config),State=RuntimeState.Quiescent,Origin="operator-confirmed",Requester=actor });
await JsonFiles.WriteAsync(config.InstalledManifestPath,new LauncherManifest { AppId="demo",Version="1",Platform=config.TargetPlatform,EntryPoint="game",Files=[new() {Path="game",Size=7,Sha256=new string('a',64)}] });
RuntimeLaunchTicket? ticket=null;
if(operation is "attach" or "started" or "complete") ticket=RuntimeStore.Begin(config,actor,actor.Executable);
if(operation is "started" or "complete") RuntimeStore.Attach(config,ticket!,actor,actor.Executable);
if(operation=="complete") RuntimeStore.Report(config,ticket!,actor,false);
var service=operation.StartsWith("service-",StringComparison.Ordinal);
if(service) RuntimeServiceState.RequireSelection(config,"1");
if(operation is "service-healthy" or "service-failure" or "service-confirm") RuntimeServiceState.Starting(config,"backup");
var target=service?RuntimeServiceState.SnapshotPath(config):RuntimeStore.RecordPath(config);
var hit=0;
RuntimeStatePersistence.Boundary.Value=(path,point)=>
{
    if(path!=target || point!=boundary || ++hit!=(operation=="service-confirm"?2:1)) return;
    Console.WriteLine(JsonSerializer.Serialize(new { ready=true,path,config=configPath,operation,boundary })); Console.Out.Flush();
    _=Console.ReadLine(); throw new InvalidOperationException("Controller must terminate the owned harness at the boundary.");
};
switch(operation)
{
    case "begin": RuntimeStore.Begin(config,actor,actor.Executable); break;
    case "attach": RuntimeStore.Attach(config,ticket!,actor,actor.Executable); break;
    case "started": RuntimeStore.Report(config,ticket!,actor,false); break;
    case "complete": RuntimeStore.Report(config,ticket!,actor,true); break;
    case "recover": RuntimeStore.Recover(config,actor,true); break;
    case "service-starting": RuntimeServiceState.Starting(config,"backup"); break;
    case "service-healthy": RuntimeServiceState.Healthy(config); break;
    case "service-failure": RuntimeServiceState.RecordFailure(config,"backup"); break;
    case "service-confirm": RuntimeServiceState.ConfirmSelection(config,actor,"1"); break;
    default: throw new ArgumentException("Unknown test operation");
}

static void VerifyDeadlineSample()
{
    var root = Directory.CreateTempSubdirectory("uedt-deadline-");
    try
    {
        var schedule = Path.Combine(root.FullName, "exit-timestamp");
        var request = new RuntimeHostRequest(Environment.ProcessPath!, root.FullName, ["launch-deadline-payload", schedule]);
        var grace = TimeSpan.FromSeconds(2);
        long boundary = 0;
        var firstSample = true;
        var result = NativeProcessFamily.Run(request, _ =>
        {
            boundary = Stopwatch.GetTimestamp() + 2 * Stopwatch.Frequency;
            var exit = boundary + Stopwatch.Frequency * 12 / 1000;
            File.WriteAllText(schedule + ".tmp", exit.ToString(System.Globalization.CultureInfo.InvariantCulture));
            File.Move(schedule + ".tmp", schedule);
        }, grace, _ => { }, afterLiveSample: () =>
        {
            if (!firstSample) return;
            firstSample = false;
            // A fixed 25 ms sleep here would pass the injected exit at deadline + 12 ms.
            WaitUntil(boundary - Stopwatch.Frequency * 5 / 1000);
        });
        if (firstSample || result.RootExitCode != 0 || !result.GraceSurvived)
            throw new InvalidOperationException("The interval between the deadline and the next ordinary poll needs its own sample.");
        RuntimeLauncher.ValidateCompletedLaunch(result, Guid.NewGuid().ToString("N"), null);
    }
    finally { root.Delete(recursive: true); }
}

static void WaitUntil(long timestamp)
{
    while (Stopwatch.GetTimestamp() < timestamp - Stopwatch.Frequency * 30 / 1000) Thread.Sleep(10);
    while (Stopwatch.GetTimestamp() < timestamp) Thread.SpinWait(32);
}

static async Task VerifyCompletedLaunchAsync()
{
    var root = Directory.CreateTempSubdirectory("uedt-late-ack-");
    try
    {
        var executable = Environment.ProcessPath!;
        var marker = Path.Combine(root.FullName, "payload-finished");
        var config = new LauncherConfig
        {
            ProjectId = "demo", InstallDir = Path.Combine(root.FullName, "app"), StateRootDir = Path.Combine(root.FullName, "state"),
            LaunchArguments = ["launch-observation-payload", marker]
        };
        LauncherPaths.ResolveInPlace(config, Path.Combine(root.FullName, "config.json"));
        Directory.CreateDirectory(config.InstallDir);
        var entry = Path.GetFileName(executable);
        var payload = Path.Combine(config.InstallDir, entry);
        File.Copy(executable, payload);
        if (OperatingSystem.IsLinux()) File.SetUnixFileMode(payload, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        await JsonFiles.WriteAsync(config.InstalledManifestPath, new LauncherManifest
        {
            AppId = "demo", Version = "1", Platform = config.TargetPlatform, EntryPoint = entry,
            Files = [new() { Path = entry, Size = new FileInfo(payload).Length, Sha256 = await Hashing.Sha256FileAsync(payload) }]
        });
        RuntimeStore.Initialize(config);
        var ticket = RuntimeStore.Begin(config, RuntimeIdentities.Current(), executable);
        var start = new System.Diagnostics.ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
            // Match the published launcher's host startup. The host protects all of its control handles.
            RedirectStandardError = true,
            ArgumentList = { "launch-observation-host", marker }
        };
        using var host = System.Diagnostics.Process.Start(start)!;
        try
        {
            await host.StandardInput.WriteLineAsync(JsonSerializer.Serialize(
                new RuntimeHostSession(config, ticket, null, GraceSeconds: 1), JsonFiles.Options).ReplaceLineEndings(""));
            host.StandardInput.Close();
            var line = await host.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(25));
            await host.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            using var message = JsonDocument.Parse(line ?? "");
            var state = message.RootElement.GetProperty("state").GetString();
            var code = message.RootElement.TryGetProperty("code", out var reason) ? reason.GetString() : null;
            var error = message.RootElement.TryGetProperty("error", out var kind) ? kind.GetString() : null;
            var runtime = RuntimeStore.Observe(config).State;
            if (host.ExitCode != 0 || state != "completed" || runtime != RuntimeState.Quiescent)
                throw new InvalidOperationException(
                    $"Expected a terminal response and quiescent runtime. State={state}, code={code}, error={error}, exit={host.ExitCode}, runtime={runtime}.");
            var terminal = message.RootElement.GetProperty("result").Deserialize<RuntimeFamilyResult>()!;
            var warning = RuntimeLauncher.ValidateCompletedLaunch(terminal, ticket.AttemptId, null);
            if (!terminal.GraceSurvived || warning is not null)
                throw new InvalidOperationException("Delayed registration must preserve proven grace survival without a launch warning.");
        }
        finally
        {
            if (!host.HasExited) host.Kill();
        }
    }
    finally { root.Delete(recursive: true); }
}
