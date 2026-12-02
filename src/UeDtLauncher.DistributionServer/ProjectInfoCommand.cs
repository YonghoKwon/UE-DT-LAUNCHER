using System.Text.Json;
using UeDtLauncher.Distribution.Authority;

namespace UeDtLauncher.Distribution;

internal static class ProjectInfoCommand
{
    internal const string Help = "project-info show|set|unset|rollback --project <id>; set [--display-name <name>] [--hero <file>] [--thumbnail <file>]; unset [--field display-name|hero|thumbnail]. Mutations require interactive confirmation.";

    internal static async Task<int> RunAsync(DistributionSettings settings, string[] args, TextReader input, TextWriter output,
        bool interactive, CancellationToken token = default, OperationsConsolePrompt? guided = null)
    {
        var action = args.FirstOrDefault() ?? "";
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        var allowed = action switch
        {
            "set" => new[] { "--project", "--display-name", "--hero", "--thumbnail" },
            "unset" => ["--project", "--field"],
            "show" or "rollback" => ["--project"],
            _ => throw new ArgumentException(Help)
        };
        for (var i = 1; i < args.Length; i += 2)
        {
            if (i + 1 == args.Length || !allowed.Contains(args[i]) || !options.TryAdd(args[i], args[i + 1]))
                throw new ArgumentException(Help);
        }
        if (!options.TryGetValue("--project", out var project) || (action == "set" && options.Count == 1))
            throw new ArgumentException(Help);
        ReleaseSidecar.Segment(project);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(settings.Root));
        ProjectInfoHistory prior;
        using (DistributionMaintenanceLease.Acquire(root, false, create: false))
        {
            var snapshot = AuthorityStore.InspectExisting(root, validateHistory: false);
            prior = new CatalogAuthority(snapshot.Store, root).InspectProject(project, snapshot);
        }
        if (action == "show")
        {
            output.WriteLine(JsonSerializer.Serialize(new { Project = project, Info = prior }, JsonFiles.Options));
            return 0;
        }
        if (!interactive) throw new InvalidOperationException("Project info changes require a terminal for confirmation.");
        var name = options.GetValueOrDefault("--display-name")?.Trim();
        if (!CatalogAuthority.ValidName(name)) throw new InvalidDataException("Project display name must contain 1–128 characters without controls.");
        var hero = options.TryGetValue("--hero", out var heroPath) ? ProjectImageInput.Read(heroPath) : null;
        var thumbnail = options.TryGetValue("--thumbnail", out var thumbnailPath) ? ProjectImageInput.Read(thumbnailPath) : null;
        var candidate = action switch
        {
            "set" => new(name ?? prior.Current.DisplayName, hero?.Image ?? prior.Current.Hero, thumbnail?.Image ?? prior.Current.Thumbnail),
            "unset" => Unset(prior.Current, options.GetValueOrDefault("--field")),
            _ => prior.Previous ?? throw new InvalidOperationException("No previous project info is available.")
        };
        output.WriteLine(JsonSerializer.Serialize(new { Project = project, prior.Revision, prior.Current, Proposed = candidate }, JsonFiles.Options));
        if (candidate == prior.Current)
        {
            output.WriteLine("Project info already matches the requested value.");
            return 0;
        }
        if (guided is not null)
        {
            if (!await guided.ConfirmAsync("프로젝트 정보 " + action, project, "미리 본 표시 이름과 이미지를 적용합니다.", token))
                return 1;
        }
        else
        {
            output.WriteLine($"Type the project ID '{project}' to apply.");
            if (await input.ReadLineAsync(token) != project)
            {
                output.WriteLine("Confirmation did not match. Project info was unchanged.");
                return 1;
            }
        }
        using var format = CatalogFormatLease.Acquire(root);
        using var lease = DistributionMaintenanceLease.Acquire(root, false, create: false);
        CatalogFormatLease.RequireActivePublish(root);
        var authority = AuthorityStore.InspectExisting(root, validateHistory: false).Store;
        var result = new CatalogAuthority(authority, root).ChangeProject(project, prior.Revision, action, candidate,
            new[] { hero, thumbnail }.OfType<ProjectImageInput>().ToArray());
        output.WriteLine(JsonSerializer.Serialize(new { Project = project, Info = result }, JsonFiles.Options));
        if (guided is not null)
            OperationsConsole.WriteLatest(output, () =>
            {
                var snapshot = authority.ReadSnapshot();
                var current = new CatalogAuthority(authority, root).InspectProject(project, snapshot);
                output.WriteLine(JsonSerializer.Serialize(new { Project = project, Info = current }, JsonFiles.Options));
            });
        return 0;
    }

    private static ProjectInfo Unset(ProjectInfo current, string? field) => field switch
    {
        null => new(),
        "display-name" => current with { DisplayName = null },
        "hero" => current with { Hero = null },
        "thumbnail" => current with { Thumbnail = null },
        _ => throw new ArgumentException(Help)
    };

}
