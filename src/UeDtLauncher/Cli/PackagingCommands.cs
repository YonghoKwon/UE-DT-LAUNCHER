using System.Text.Json;

namespace UeDtLauncher;

public static partial class Program
{
    private static async Task<int> GenerateSidecarAsync(string[] args)
    {
        var input = await ReleaseMetadataInput.ReadAsync(args, detectPackage: true);
        var zip = ReleaseMetadataInput.RequireZip(Get(args, "--zip"));
        if (input.AutoPrepare)
            return await GenerateDetectedPackageAsync(args, zip, input);
        if (Has(args, "--dry-run") || Get(args, "--output-dir") is not null)
            throw new CliArgumentException("Omit --entry-point or supply --build to prepare an Unreal package.");
        var output = Get(args, "--output") ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(zip))!, "release.json");
        var entryWarning = PublishPackageArchive.ClassifyExistingZip(zip, input.Metadata, input.Detection!);
        try { await SidecarPackageValidator.GenerateAsync(zip, output, input.Metadata); }
        catch (ReleaseDocumentSizeException)
        {
            throw new CliArgumentException("release.json exceeds 1 MiB.");
        }
        Console.WriteLine("외부 release.json 생성 완료");
        if (entryWarning is not null) Console.Error.WriteLine(entryWarning);
        if (input.Metadata.Build is { } build)
            Console.WriteLine($"Detected {build}: {input.Metadata.ReleaseId}");
        else
            input.WriteSummary(Console.Out);
        return 0;
    }

    private static async Task<int> GenerateDetectedPackageAsync(string[] args, string zip, ReleaseMetadataInput input)
    {
        if (Get(args, "--output") is not null || Get(args, "--payload-root") is not null)
            throw new CliArgumentException("Detected packages determine the payload root and use --output-dir.");
        if (Has(args, "--dry-run"))
        {
            var plan = await PublishPackageArchive.PrepareAsync(zip, input.Metadata, null, input.Detection);
            MachineStdout().WriteLine(JsonSerializer.Serialize(new { DryRun = true, input.Metadata.ReleaseId, plan }, JsonFiles.Options));
            return 0;
        }
        RequirePackageConfirmation(args, input);
        var destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Required(args, "--output-dir")));
        var result = await WriteDetectedPackageAsync(zip, destination, input);
        MachineStdout().WriteLine(JsonSerializer.Serialize(new { OutputDirectory = destination, input.Metadata.ReleaseId, plan = result }, JsonFiles.Options));
        return 0;
    }

    private static async Task<int> PreparePackageAsync(string[] args)
    {
        if (Get(args, "--output") is not null || Get(args, "--payload-root") is not null || Get(args, "--entry-point") is not null)
            throw new CliArgumentException("prepare-package detects the entry and payload root and writes to --output-dir.");
        var source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Required(args, "--source")));
        var input = await ReleaseMetadataInput.ReadAsync(args, detectPackage: true, requireDetection: true);
        var plan = await PublishPackageArchive.PrepareAsync(source, input.Metadata, null, input.Detection);
        var release = input.Metadata;
        var folderName = $"upload-{release.ProjectId}-{release.Version}-{release.Environment}-{release.Channel}-{release.Platform}";
        if (folderName.Length > 128)
        {
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(folderName)));
            folderName = folderName[..95] + "-" + hash[..32].ToLowerInvariant();
        }
        var output = Get(args, "--output-dir") ?? Path.Combine(Path.GetDirectoryName(source)!, folderName);
        var destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(output));
        var ftpDirectory = "/dt/store/ftp-inbox/" + folderName;
        var intakeCommand = "/dt/tools/uedt-intake.sh " + ftpDirectory;
        MachineStdout().WriteLine(JsonSerializer.Serialize(new
        {
            DryRun = Has(args, "--dry-run"), release.ReleaseId, OutputDirectory = destination, plan,
            FtpDirectory = ftpDirectory, IntakeCommand = intakeCommand
        }, JsonFiles.Options));
        if (Has(args, "--dry-run")) return 0;
        if (!Has(args, "--confirm"))
        {
            if (Console.IsInputRedirected)
                throw new CliArgumentException("Use --confirm to prepare a package when input is redirected.");
            DocumentProgress.Write("Create the FTP package shown above? [y/N] ");
            DocumentProgress.Flush();
            if (!string.Equals(Console.ReadLine()?.Trim(), "y", StringComparison.OrdinalIgnoreCase))
            {
                DocumentProgress.WriteLine("Package preparation canceled.");
                return 0;
            }
        }
        await WriteDetectedPackageAsync(source, destination, input, plan);
        DocumentProgress.WriteLine("Package ready: " + destination);
        DocumentProgress.WriteLine("Upload package.zip and release.json to " + ftpDirectory);
        DocumentProgress.WriteLine("Operator command after FTP transfer: " + intakeCommand);
        return 0;
    }

    private static async Task<PublishPackagePlan> WriteDetectedPackageAsync(string source, string destination,
        ReleaseMetadataInput input, PublishPackagePlan? confirmedPlan = null)
    {
        var parent = Path.GetDirectoryName(destination);
        if (parent is null || !Directory.Exists(parent) || File.Exists(destination) || Directory.Exists(destination))
            throw new CliArgumentException("--output-dir must name a new folder under an existing directory.");
        if (Directory.Exists(source) && PublishPackageArchive.IsWithinSource(source, destination))
            throw new CliArgumentException("The output folder must be outside the source package.");

        var work = Directory.CreateDirectory(Path.Combine(parent, ".uedt-package-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var package = Path.Combine(work, "package.zip");
            var plan = await PublishPackageArchive.PrepareAsync(source, input.Metadata, package, input.Detection);
            if (confirmedPlan is not null && (confirmedPlan != plan with { ExecutablePaths = confirmedPlan.ExecutablePaths } ||
                    !confirmedPlan.ExecutablePaths.SequenceEqual(plan.ExecutablePaths)))
                throw new CliArgumentException("Package details changed after preview. Review the new preview before continuing.");
            await SidecarPackageValidator.GenerateAsync(package, Path.Combine(work, "release.json"), input.Metadata);
            Directory.Move(work, destination);
            return plan;
        }
        finally
        {
            if (Directory.Exists(work)) Directory.Delete(work, recursive: true);
        }
    }

    private static async Task<int> PublishReleaseAsync(string[] args)
    {
        var options = new AtomicReleasePublishOptions
        {
            PackageDir = Required(args, "--package-dir"),
            ServerRoot = Required(args, "--server-root"),
            BaseUrlRoot = Required(args, "--base-url-root"),
            ProjectId = Required(args, "--project-id"),
            DisplayName = Get(args, "--display-name") ?? Required(args, "--project-id"),
            Version = Required(args, "--version"),
            Environment = Get(args, "--environment") ?? "prod",
            Channel = Get(args, "--channel") ?? "stable",
            Platform = Required(args, "--platform"),
            EntryPoint = Required(args, "--entry-point"),
            CatalogProfile = Get(args, "--catalog-profile") ?? "general",
            AllowedClientProfiles = (Get(args, "--allowed-profiles") ?? string.Empty)
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList(),
            Notes = Get(args, "--notes"),
            SetLatest = Has(args, "--set-latest"),
            DryRun = Has(args, "--dry-run"),
            ReplaceExisting = Has(args, "--replace"),
            AllowUnsigned = Has(args, "--allow-unsigned"),
            PrivateKeyPath = Get(args, "--private-key"),
            SigningKeyId = Get(args, "--key-id")
        };
        var report = await AtomicReleasePublisher.PublishAsync(options);
        MachineStdout().WriteLine(JsonSerializer.Serialize(report, JsonFiles.Options));
        return 0;
    }

    private static async Task<int> GenerateSigningKeyAsync(string[] args)
    {
        var privateKeyPath = Required(args, "--private-key");
        var publicKeyPath = Required(args, "--public-key");
        if (File.Exists(privateKeyPath) || File.Exists(publicKeyPath))
            throw new IOException("Signing key output already exists; refusing to overwrite it.");
        using var key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(privateKeyPath))!);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(publicKeyPath))!);
        await File.WriteAllTextAsync(privateKeyPath, key.ExportECPrivateKeyPem());
        await File.WriteAllTextAsync(publicKeyPath, key.ExportSubjectPublicKeyInfoPem());
        Console.WriteLine($"Signing key pair generated. Keep private key offline: {privateKeyPath}");
        Console.WriteLine($"Public key: {publicKeyPath}");
        return 0;
    }

    private static async Task<int> GenerateManifestAsync(string[] args)
    {
        var packageDir = Required(args, "--package-dir");
        var output = Get(args, "--output") ?? Path.Combine(packageDir, "manifest.json");
        var baseUrl = Required(args, "--base-url");
        var entryPoint = Required(args, "--entry-point");
        var version = Get(args, "--version") ?? "1.0.0";
        var channel = Get(args, "--channel") ?? "stable";
        var platform = Get(args, "--platform") ?? (OperatingSystem.IsWindows() ? "windows-x64" : "linux-x64");
        var appId = Get(args, "--app-id");

        KnownValues.ValidatePlatform(platform);
        KnownValues.ValidateChannel(channel);
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var baseUri) || (baseUri.Scheme != Uri.UriSchemeHttp && baseUri.Scheme != Uri.UriSchemeHttps))
        {
            Console.Error.WriteLine("WARNING: --base-url should be an absolute http(s) URL the client can reach. Manifest file URLs are built from it.");
        }

        await ManifestGenerator.GenerateAsync(packageDir, output, baseUrl, entryPoint, version, channel, platform, appId);
        return 0;
    }

    private static async Task<int> UpdateCatalogAsync(string[] args)
    {
        var catalogPath = Required(args, "--catalog");
        var projectId = Required(args, "--project-id");
        var version = Required(args, "--version");
        var environment = Get(args, "--environment") ?? "prod";
        var channel = Get(args, "--channel") ?? "stable";
        var platform = Get(args, "--platform") ?? (OperatingSystem.IsWindows() ? "windows-x64" : "linux-x64");

        KnownValues.ValidateReleaseTuple(platform, environment, channel);

        if (Has(args, "--remove"))
        {
            await CatalogUpdater.RemoveReleaseAsync(catalogPath, projectId, version, environment, channel, platform, Has(args, "--remove-project-if-empty"));
            Console.WriteLine($"Release removed (if present): {projectId} {version} {environment}/{channel}/{platform}");
            Console.WriteLine($"Catalog updated: {catalogPath}");
            return 0;
        }

        var profiles = (Get(args, "--allowed-profiles") ?? "general")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();

        await CatalogUpdater.UpsertReleaseAsync(catalogPath, new CatalogReleaseUpdate
        {
            ProjectId = projectId,
            DisplayName = Get(args, "--display-name") ?? projectId,
            Version = version,
            Environment = environment,
            Channel = channel,
            Platform = platform,
            ManifestUrl = Required(args, "--manifest-url"),
            ManifestSignatureUrl = Get(args, "--manifest-signature-url"),
            AllowedClientProfiles = profiles,
            Notes = Get(args, "--notes"),
            SetLatest = Has(args, "--set-latest")
        });

        Console.WriteLine($"Release upserted: {projectId} {version} {environment}/{channel}/{platform} (profiles: {string.Join(",", profiles)})");
        Console.WriteLine($"Catalog updated: {catalogPath}");
        return 0;
    }

    private static async Task<int> ListReleasesAsync(string[] args)
    {
        var catalogPath = Required(args, "--catalog");
        var projectFilter = Get(args, "--project");
        var catalog = await JsonFiles.ReadAsync<DistributionCatalog>(catalogPath);

        var projects = catalog.Projects
            .Where(p => string.IsNullOrWhiteSpace(projectFilter) || string.Equals(p.ProjectId, projectFilter, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (projects.Count == 0)
        {
            Console.WriteLine(string.IsNullOrWhiteSpace(projectFilter) ? "Catalog has no projects." : $"Project not found: {projectFilter}");
            return 0;
        }

        foreach (var project in projects)
        {
            Console.WriteLine($"{project.ProjectId}  ({project.DisplayName})  — {project.Releases.Count} release(s)");
            foreach (var r in project.Releases.OrderBy(r => r.Environment).ThenBy(r => r.Channel).ThenBy(r => r.Platform).ThenBy(r => r.Version))
            {
                var latest = r.IsLatest ? " [latest]" : string.Empty;
                Console.WriteLine($"  {r.Version,-14} {r.Environment,-5}/{r.Channel,-7}/{r.Platform,-12} profiles=[{string.Join(",", r.AllowedClientProfiles)}]{latest}");
            }
        }

        return 0;
    }

    private static async Task<int> GenerateNginxAclAsync(string[] args)
    {
        var allowlistPath = Required(args, "--allowlist");
        var output = Get(args, "--output");
        var allowlist = await JsonFiles.ReadAsync<ProjectIpAllowlist>(allowlistPath);
        var config = NginxAclGenerator.Generate(allowlist);

        if (string.IsNullOrWhiteSpace(output))
        {
            Console.WriteLine(config);
        }
        else
        {
            await File.WriteAllTextAsync(output, config);
            Console.WriteLine($"Nginx per-project IP ACL written: {output}");
            Console.WriteLine("Include it ABOVE the generic /projects/ location blocks, then: sudo nginx -t && sudo systemctl reload nginx");
        }

        return 0;
    }

    private static async Task<int> SignManifestAsync(string[] args)
    {
        var manifestPath = Required(args, "--manifest");
        var privateKeyPath = Required(args, "--private-key");
        var keyId = Get(args, "--key-id");
        var output = Get(args, "--output") ?? manifestPath + ".sig";
        var payload = await File.ReadAllTextAsync(manifestPath);
        var privateKey = await File.ReadAllTextAsync(privateKeyPath);
        var signature = ManifestSignatureVerifier.Sign(payload, privateKey);
        if (string.IsNullOrWhiteSpace(keyId))
        {
            await File.WriteAllTextAsync(output, signature);
        }
        else
        {
            await JsonFiles.WriteAsync(output, new DetachedSignatureEnvelope { KeyId = keyId, Signature = signature });
        }
        Console.WriteLine($"Manifest signature written: {output}");
        return 0;
    }

}
