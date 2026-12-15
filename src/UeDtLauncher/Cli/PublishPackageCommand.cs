using System.Text.Json;

namespace UeDtLauncher;

public static partial class Program
{
    private sealed record PackageUploadWork(string Id, string Origin);

    private static async Task<int> PublishPackageAsync(string[] args)
    {
        var resume = Get(args, "--resume");
        var source = Get(args, "--source");
        var dryRun = Has(args, "--dry-run");
        if ((resume is null) == (source is null) || resume is not null && dryRun)
            throw new CliArgumentException("Use --source to prepare a package, or --resume to continue saved work.");
        using var cancel = new CancellationTokenSource();
        ConsoleCancelEventHandler stop = (_, e) => { e.Cancel = true; cancel.Cancel(); };
        Console.CancelKeyPress += stop;
        try
        {
            var token = cancel.Token;
            ReleaseMetadataInput? input = null;
            if (resume is null)
            {
                if (Get(args, "--payload-root") is not null)
                    throw new CliArgumentException("publish-package determines the payload root.");
                input = await PackageInputException.RunAsync(PackageInputPath(args, "--source"),
                    () => ReleaseMetadataInput.ReadAsync(args, detectPackage: true,
                        legacyPlatform: OperatingSystem.IsWindows() ? "windows-x64" : "linux-x64"));
                if (dryRun)
                {
                    var plan = await PackageInputException.RunAsync(source!, () =>
                        PublishPackageArchive.PrepareAsync(source!, input.Metadata, null, input.Detection, token, new PackProgress()));
                    WriteDuplicateSummary(plan);
                    MachineStdout().WriteLine(JsonSerializer.Serialize(new { DryRun = true, input.Metadata.ReleaseId, plan }, JsonFiles.Options));
                    return 0;
                }
                RequirePackageConfirmation(args, input);
            }
            else if (Get(args, "--build") is not null || Has(args, "--include-debug-symbols"))
                throw new CliArgumentException("Resume uses the saved release fields.");
            var configPath = Path.GetFullPath(Get(args, "--config") ?? LauncherSlotPaths.Default(Path.Combine(LauncherUpdateStartup.BaseDirectory, "launcher.config.json")));
            var config = await LoadClientConfigAsync(configPath, token, readOnly: true);
            if (config.IsManagedDeployment || config.SchemaVersion != 3 || config.Security.AuthenticationMode != "request-signature-v1")
                throw new CliArgumentException("Provide a portable schema 3 request-signature launcher configuration.");
            var origin = RequestSignatures.Origin(new Uri(config.DistributionServerUrl!, UriKind.Absolute));
            var work = resume is null ? LauncherSlotPaths.CreateTemporaryDirectory("uedt-publish-") : Path.GetFullPath(LauncherSlotPaths.Writable(resume));
            var zip = SafePath.ResolveInsideChecked(work, "package.zip");
            var sidecar = SafePath.ResolveInsideChecked(work, "release.json");
            var journal = SafePath.ResolveInsideChecked(work, "publish-work.json");
            PackageUploadWork state;
            if (resume is null)
            {
                state = new(Guid.NewGuid().ToString("N"), origin);
                try
                {
                    var progress = new PackProgress();
                    var plan = await PackageInputException.RunAsync(source!, () =>
                        PublishPackageArchive.PrepareAsync(source!, input!.Metadata, zip, input.Detection, token, progress));
                    WriteDuplicateSummary(plan);
                    if (plan.Build is not null && !Has(args, "--confirm"))
                        throw new CliArgumentException("Preview the detected package with --dry-run, then use --confirm to upload.");
                    if (plan.EntryPointWarning is { } warning) Console.Error.WriteLine(warning);
                    await PackageInputException.RunAsync(source!, async () =>
                    {
                        await SidecarPackageValidator.GenerateAsync(zip, sidecar, input!.Metadata, token, progress);
                        return true;
                    });
                    await JsonFiles.WriteAsync(journal, state, overwrite: false, cancellationToken: token);
                }
                catch
                {
                    Directory.Delete(work, recursive: true);
                    throw;
                }
            }
            else
            {
                if (Get(args, "--project-id") is not null || Get(args, "--version") is not null ||
                    Get(args, "--entry-point") is not null || Get(args, "--platform") is not null)
                    throw new CliArgumentException("Resume uses the saved release fields.");
                state = await JsonFiles.ReadAsync<PackageUploadWork>(journal, token);
                if (state.Origin != origin) throw new CliArgumentException("Saved package belongs to a different distribution origin.");
            }
            DocumentProgress.WriteLine("Saved work: " + work);
            var sent = await PackageHttpPublisher.SendAsync(config, state.Id, zip, sidecar, (done, total) =>
            {
                if (done == total || done % 128 == 0) DocumentProgress.WriteLine($"Uploaded chunks: {done}/{total}");
            }, token);
            MachineStdout().WriteLine(JsonSerializer.Serialize(sent, JsonFiles.Options));
            return sent.State == "submitted" && sent.IntakeState is "pending" or "published" ? 0 : 1;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            Console.Error.WriteLine("Upload stopped. If a saved work folder was displayed, use it with --resume.");
            return 1;
        }
        finally { Console.CancelKeyPress -= stop; }
    }

    private static void RequirePackageConfirmation(string[] args, ReleaseMetadataInput input)
    {
        if (input.AutoPrepare && !Has(args, "--confirm"))
            throw new CliArgumentException("Preview the detected package with --dry-run, then use --confirm to proceed.");
    }
}
