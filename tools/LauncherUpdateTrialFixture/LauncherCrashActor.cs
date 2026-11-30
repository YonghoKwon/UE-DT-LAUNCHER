using System.Diagnostics;
using System.IO.Pipes;
using UeDtLauncher;

// Test fixture only. The parent owns all three process handles and the private root.
internal static class LauncherCrashActor
{
    private sealed record Specification(string Root, string Platform, string Operation, bool After,
        LauncherUpdateState Initial, LauncherUpdateSlot Candidate, string Attempt, string Channel);

    internal static async Task<int> RunAsync(string file, string role)
    {
        var spec = await JsonFiles.ReadAsync<Specification>(file);
        var update = new PortableLauncherUpdate(spec.Root, spec.Platform, "general");
        var owner = spec.Operation is "Health" or "Window" || spec.Operation == "Ack" && !spec.After
            ? "candidate" : "controller";
        using var previous = role == "previous"
            ? SingleInstanceLock.Acquire(Path.Combine(spec.Root, "fixture-previous-process.lock")) : null;
        if (role == "previous" && !update.ConfirmedSlots(update.ReadState()).Contains(spec.Initial.Active))
            throw new InvalidDataException("The previous fixture process has no confirmed slot.");
        SingleInstanceLock? waitingController = null;
        if (role == "controller" && spec.Operation is ("Health" or "Window") && !update.TryLock(out waitingController))
            throw new IOException("Fixture update lease unavailable.");
        using var waiting = waitingController;
        Console.WriteLine("ready");
        if (Console.ReadLine() != "start") return 2;
        if (spec.Operation == "Ack")
        {
            if (role == "controller") await ControllerAckAsync(update, spec);
            else if (role == "candidate") await CandidateAckAsync(update, spec);
        }
        else if (role == owner) RunStorageOperation(update, spec);
        Console.WriteLine("done");
        return Console.ReadLine() == "exit" ? 0 : 3;
    }

    private static void Pause()
    {
        Console.WriteLine("cut");
        if (Console.ReadLine() != "resume") throw new IOException("Fixture controller disconnected.");
    }

    private static void RunStorageOperation(PortableLauncherUpdate update, Specification spec)
    {
        SingleInstanceLock? lease = null;
        var candidateWriter = spec.Operation is "Health" or "Window";
        if (!candidateWriter && !update.TryLock(out lease)) throw new IOException("Fixture update lease unavailable.");
        using (lease)
        {
            var target = spec.Operation switch
            {
                "Health" => spec.Attempt + ".health",
                "Window" => spec.Attempt + ".window",
                "Confirmation" => spec.Attempt + ".confirmed",
                _ => "general.json"
            };
            if (spec.Operation == "Cleanup")
            {
                if (!spec.After) Pause();
                update.RecoverInterruptedDownloads();
                if (spec.After) Pause();
                return;
            }

            var ordinal = 0;
            var expectedWrite = spec.Operation == "RecoverActive" ? 2 : 1;
            var boundary = spec.Operation == "SnapshotFlush"
                ? spec.After && OperatingSystem.IsLinux() ? "directory-flush" : spec.After ? "ack" : "flush"
                : spec.After ? "ack" : "replace";
            RuntimeStatePersistence.Boundary.Value = (path, edge) =>
            {
                if (Path.GetFileName(path) == target && edge == boundary && ++ordinal == expectedWrite) Pause();
            };
            try
            {
                var state = update.ReadState();
                switch (spec.Operation)
                {
                    case "Pending": update.Save(state with { Pending = spec.Candidate }); break;
                    case "Trial": update.Save(state with { Trial = spec.Candidate }); break;
                    case "Publish": update.Commit(spec.Candidate, spec.Attempt); break;
                    case "RejectCommitted":
                        if (!update.RejectCommitted(spec.Initial, spec.Candidate, spec.Attempt, "candidate-exited"))
                            throw new InvalidOperationException("Committed attempt changed.");
                        break;
                    case "Reject": update.Reject(state, spec.Candidate, "candidate-exited"); break;
                    case "Revoke": update.Save(state with { Pending = null }); break;
                    case "RecoverTrial":
                    case "RecoverActive": update.RecoverStartupState(); break;
                    case "StorageSet": update.Save(state with { StorageLimited = true, StorageLimitedVersion = spec.Candidate.Version }); break;
                    case "StorageClear": update.Save(state with { StorageLimited = false, StorageLimitedVersion = null }); break;
                    case "Health": update.WriteHealth(spec.Attempt, spec.Candidate); break;
                    case "Window": update.WriteWindowStarted(spec.Attempt, spec.Candidate); break;
                    case "Confirmation":
                        var proof = JsonFiles.ReadAsync<LauncherUpdateHealth>(Path.Combine(spec.Root, "launcher-update-state",
                            spec.Attempt + ".health")).GetAwaiter().GetResult();
                        update.ConfirmCandidate(spec.Candidate, spec.Attempt, proof.Pid);
                        break;
                    case "SnapshotFlush": update.Save(state with { StorageLimited = true }); break;
                    default: throw new InvalidOperationException("Unknown fixture write.");
                }
            }
            finally { RuntimeStatePersistence.Boundary.Value = null; }
        }
    }

    private static async Task ControllerAckAsync(PortableLauncherUpdate update, Specification spec)
    {
        if (!update.TryLock(out var lease)) throw new IOException("Fixture update lease unavailable.");
        using var writing = lease;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var pipe = new NamedPipeServerStream(spec.Channel, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        await pipe.WaitForConnectionAsync(deadline.Token);
        var pid = int.Parse(await File.ReadAllTextAsync(Path.Combine(spec.Root, "candidate.pid"), deadline.Token));
        try
        {
            await LauncherUpdateStartup.CompleteTrialAsync(pipe, () => { },
                () =>
                {
                    if (!update.HasHealth(spec.Attempt, spec.Candidate, pid))
                        throw new InvalidDataException("Fixture candidate health missing.");
                },
                () =>
                {
                    if (spec.After) Pause();
                    using var candidate = Process.GetProcessById(pid);
                    if (candidate.HasExited) throw new InvalidDataException("Fixture candidate exited.");
                    update.ConfirmCandidate(spec.Candidate, spec.Attempt, pid);
                    update.Commit(spec.Candidate, spec.Attempt);
                }, deadline.Token);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException or InvalidOperationException)
        {
            update.Reject(update.ReadState(), spec.Candidate, "candidate-exited");
        }
    }

    private static async Task CandidateAckAsync(PortableLauncherUpdate update, Specification spec)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await File.WriteAllTextAsync(Path.Combine(spec.Root, "candidate.pid"), Environment.ProcessId.ToString(), deadline.Token);
        await using var pipe = new NamedPipeClientStream(".", spec.Channel, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(deadline.Token);
        try
        {
            await pipe.WriteAsync(new byte[] { 1 }, deadline.Token);
            await LauncherUpdateStartup.ReadPhaseAsync(pipe, 2, deadline.Token);
            update.WriteHealth(spec.Attempt, spec.Candidate);
            if (spec.Platform == "windows-x64") update.WriteWindowStarted(spec.Attempt, spec.Candidate);
            await pipe.WriteAsync(new byte[] { 3 }, deadline.Token);
            await LauncherUpdateStartup.ReadPhaseAsync(pipe, 4, deadline.Token);
            if (!spec.After) Pause();
            await pipe.WriteAsync(new byte[] { 5 }, deadline.Token);
            await LauncherUpdateStartup.WaitForCommitAsync(pipe,
                () => update.IsCommitted(spec.Attempt, spec.Candidate), controllerRequired: false);
        }
        catch (Exception error) when (error is IOException or InvalidDataException) { }
    }
}
