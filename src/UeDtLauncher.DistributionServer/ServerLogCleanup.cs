using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace UeDtLauncher.Distribution;

internal static partial class ServerLogCleanup
{
    internal static Task<int> RunAsync(string[] args, string crashFallback)
    {
        var checksOnly = args is ["clean", "--checks-only", ..];
        if (checksOnly) args = ["clean", ..args[2..]];
        return LogCleanupCommand.RunAsync(args, async options =>
        {
            if (!OperatingSystem.IsLinux() || getuid() == 0 || getuid() != geteuid())
                throw new UnauthorizedAccessException();
            var home = AccountHome();
            var settings = await JsonFiles.ReadAsync<DistributionSettings>(options.Config);
            LogFileCleanup.Preview Build(DistributionSettings config) => OperatingSystem.IsLinux()
                ? Preview(home, options, crashFallback, Path.GetFullPath(config.Root), checksOnly) : throw new PlatformNotSupportedException();
            return Build(settings) with
            {
                Guard = home,
                Refresh = () => Build(JsonFiles.ReadAsync<DistributionSettings>(options.Config).GetAwaiter().GetResult())
            };
        });
    }

    [SupportedOSPlatform("linux")]
    private static LogFileCleanup.Preview Preview(string home, LogCleanupCommand.Options options, string fallback, string store, bool checksOnly)
    {
        var policy = new LauncherLogPaths(protectedRoots: [store, "/dt/publish"], accountHome: home);
        var inventory = new LogFileCleanup.Inventory(policy.AllowsFile, policy.FindMountNotice);
        var logs = Path.Combine(home, "uedt-update-logs");
        var mount = policy.FindMountNotice(logs) ?? (checksOnly ? null : policy.FindMountNotice(fallback));
        if (mount is not null)
        {
            inventory.Skip(mount);
            return inventory.Plan();
        }
        var receipt = Path.Combine(logs, "log-cleanup");
        if (!policy.AllowsDirectory(receipt)) receipt = null;
        var protectedLogs = !policy.AllowsDirectory(logs);
        KeepRecent(inventory, inventory.Read(home, CheckName().IsMatch, checkMount: false)
            .Concat(protectedLogs ? [] : inventory.Read(Path.Combine(logs, "checks"), CheckName().IsMatch)), options.Keep);
        if (receipt is not null) inventory.Add(receipt, LogFileCleanup.ReceiptName().IsMatch, options.Keep, LogFileCleanup.MinimumAge);
        if (checksOnly) return inventory.Plan() with { ReceiptDirectory = receipt };
        if (policy.AllowsDirectory(fallback))
            inventory.Add(fallback, LogFileCleanup.IsCrashName, options.Keep, LogFileCleanup.MinimumAge);
        inventory.Add(home, PrepareName().IsMatch, options.Keep, LogFileCleanup.MinimumAge, checkMount: false);
        var releases = new List<(string Path, ReleaseState? State)>();
        if (!protectedLogs && Directory.Exists(logs))
        {
            var completedChecks = new List<LogFileCleanup.Item>();
            foreach (var directory in Directory.EnumerateDirectories(logs))
            {
                var name = Path.GetFileName(directory);
                if (CheckDirectory().IsMatch(name))
                    completedChecks.AddRange(inventory.Read(directory, IsCheckStep));
                if (ReleaseDirectory().IsMatch(name))
                    releases.Add((directory, ReadState(directory)));
            }
            KeepRecent(inventory, completedChecks, options.Keep);
            AddReleaseLogs(inventory, releases, options.Keep);
        }
        var approved = releases.Where(entry => entry.State is { Complete: true })
            .Select(entry => entry.State!)
            .GroupBy(state => Path.GetFileName(state.Candidate)["release-".Length..], StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group =>
            {
                var configs = group.Select(state => state.ConfigHash).Distinct().ToArray();
                return configs.Length == 1 ? configs[0] : null;
            }, StringComparer.Ordinal);
        var scratch = new List<LogFileCleanup.ScratchFolder>();
        foreach (var folder in Directory.EnumerateDirectories(home, ".uedt-site-preview-*"))
        {
            if (!ScratchName().IsMatch(Path.GetFileName(folder)) || !policy.AllowsDirectory(folder)) continue;
            try
            {
                if (policy.FindMountNotice(folder) is { } scratchMount)
                {
                    inventory.Skip(scratchMount);
                    break;
                }
                var snapshot = LogFileCleanup.ReadApprovedScratch(folder, approved);
                if (snapshot.Entries.All(entry => DateTimeOffset.UtcNow -
                        DateTimeOffset.FromUnixTimeSeconds(entry.Stamp.ModifiedSeconds) >= LogFileCleanup.MinimumAge))
                    scratch.Add(snapshot);
                else inventory.Keep(snapshot.Entries.Length);
            }
            catch (Exception error) when (LogFileCleanup.Inaccessible(error)) { inventory.Skip(); }
        }
        var plan = inventory.Plan();
        return plan with
        {
            Scratch = inventory.MountBlocked ? [] : scratch.ToArray(), ReceiptDirectory = receipt,
            SharedGuard = plan.Items.Any(item => item.Path.StartsWith(Path.Combine(logs, "release-"),
                StringComparison.Ordinal)) ? "/dt/publish" : null
        };
    }

    [SupportedOSPlatform("linux")]
    private static void AddReleaseLogs(LogFileCleanup.Inventory inventory,
        List<(string Path, ReleaseState? State)> releases, int keep)
    {
        var active = Directory.Exists("/dt/publish/dt-current")
            ? Directory.ResolveLinkTarget("/dt/publish/dt-current", returnFinalTarget: true)?.FullName : null;
        var ordered = releases.OrderByDescending(entry => entry.State?.Changed).ToArray();
        var protectedPublishes = new HashSet<string>(StringComparer.Ordinal);
        if (active is not null) protectedPublishes.Add(active);
        foreach (var entry in ordered.Where((entry, index) => index < 2 || entry.State?.Candidate == active))
        {
            if (entry.State is null) continue;
            protectedPublishes.Add(entry.State.Candidate);
            protectedPublishes.Add(entry.State.Previous);
        }
        // Any incomplete history can still be needed by resume or rollback.
        var pending = new FileInfo("/dt/.dt-setup/pending.json");
        var safe = active is not null && PublishPath().IsMatch(active) && !pending.Exists && pending.LinkTarget is null &&
            ordered.All(entry => entry.State is { Complete: true });
        var historical = new List<LogFileCleanup.Item>();
        foreach (var entry in ordered)
        {
            var steps = inventory.Read(entry.Path, StepName().IsMatch);
            if (!safe || entry.State is null || protectedPublishes.Contains(entry.State.Candidate))
                inventory.Keep(steps.Count);
            else historical.AddRange(steps);
        }
        KeepRecent(inventory, historical, keep);
    }

    private sealed record ReleaseState(string Candidate, string Previous, string? ConfigHash, bool Complete, DateTimeOffset Changed);

    [SupportedOSPlatform("linux")]
    private static ReleaseState? ReadState(string directory)
    {
        var path = Path.Combine(directory, "state.json");
        try
        {
            ProtectedCredentialFile.CheckAncestors(directory);
            using var file = LinuxFileAccess.OpenRegularRead(path);
            var stamp = LinuxFileAccess.InspectSnapshot(file.SafeFileHandle);
            if (file.Length > 1024 * 1024 || stamp.Identity.Uid != geteuid() ||
                (stamp.Identity.Mode & 0x12) != 0 || stamp.Links != 1) return null;
            using var document = JsonDocument.Parse(file);
            var state = document.RootElement;
            var candidate = state.GetProperty("candidate").GetString();
            var previous = state.GetProperty("previous").GetString();
            if (candidate is null || previous is null || !PublishPath().IsMatch(candidate) || !PublishPath().IsMatch(previous) ||
                state.GetProperty("version").GetString() != Path.GetFileName(directory)[8..]) return null;
            var complete = state.GetProperty("completed").GetInt32() == 9 &&
                (!state.TryGetProperty("rollback_started", out var rollback) || !rollback.GetBoolean());
            var config = state.TryGetProperty("config_sha", out var value) ? value.GetString() : null;
            if (config is not null && !Hash().IsMatch(config)) return null;
            return new(candidate, previous, config, complete, DateTimeOffset.FromUnixTimeSeconds(stamp.ModifiedSeconds)
                .AddTicks(stamp.ModifiedNanoseconds / 100));
        }
        catch (Exception error) when (LogFileCleanup.Inaccessible(error) || error is JsonException or
            InvalidOperationException or KeyNotFoundException) { return null; }
    }

    private static void KeepRecent(LogFileCleanup.Inventory inventory, IEnumerable<LogFileCleanup.Item> items, int keep)
    {
        var ordered = items.OrderByDescending(item => item.Modified).ToArray();
        var old = ordered.Skip(keep).Where(item => DateTimeOffset.UtcNow - item.Modified >= LogFileCleanup.MinimumAge).ToArray();
        inventory.Include(old);
        inventory.Keep(ordered.Length - old.Length);
    }

    private static bool IsCheckStep(string name) => name == "error.log" || StepName().IsMatch(name);

    private static string AccountHome()
    {
        var account = getpwuid(getuid());
        var home = account == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(Marshal.PtrToStructure<Passwd>(account).Home);
        return home is not null && Path.IsPathFullyQualified(home) ? home : throw new UnauthorizedAccessException();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Passwd
    {
        internal IntPtr Name, Password;
        internal uint UserId, GroupId;
        internal IntPtr Comment, Home, Shell;
    }

    [GeneratedRegex(@"\Auedt-(?:overview|server-paths)\.[A-Za-z0-9]+(?:\.[A-Za-z0-9]+)?\.log\z")]
    private static partial Regex CheckName();
    [GeneratedRegex(@"\A\.uedt-tool-prepare\.[A-Za-z0-9]{8}\.log\z")]
    private static partial Regex PrepareName();
    [GeneratedRegex(@"\A\.uedt-site-preview-[a-z0-9_]{8}\z")]
    private static partial Regex ScratchName();
    [GeneratedRegex(@"\A(?:preflight|verify)-[a-z0-9_]{8}\z")]
    private static partial Regex CheckDirectory();
    [GeneratedRegex(@"\Arelease-[0-9]+\.[0-9]+\.[0-9]+\z")]
    private static partial Regex ReleaseDirectory();
    [GeneratedRegex(@"\Astep-[a-z0-9_]{8}\.log\z")]
    private static partial Regex StepName();
    [GeneratedRegex(@"\A/dt/publish/dt-versions/release-[a-f0-9]{64}\z")]
    private static partial Regex PublishPath();
    [GeneratedRegex(@"\A[a-f0-9]{64}\z")]
    private static partial Regex Hash();
    [DllImport("libc")] private static extern uint getuid();
    [DllImport("libc")] private static extern uint geteuid();
    [DllImport("libc")] private static extern IntPtr getpwuid(uint uid);
}
