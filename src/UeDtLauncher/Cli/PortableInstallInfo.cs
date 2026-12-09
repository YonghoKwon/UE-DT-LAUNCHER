using System.Text.Json;

namespace UeDtLauncher;

public static partial class Program
{
    private static int ReadPortableInstallInfo(string[] args)
    {
        const int maxConfigBytes = 1024 * 1024;
        try
        {
            if (!OperatingSystem.IsLinux() || LauncherBuildInfo.Platform != "linux-x64")
                throw new InvalidDataException("Unsupported platform.");
            LauncherConfig config = new();
            if (args is [_, "--config", var path])
            {
                using var input = PortableConfigGeneration.OpenForRead(path);
                if (input.Length > maxConfigBytes) throw new InvalidDataException("Configuration exceeds the probe limit.");
                var bytes = new byte[checked((int)input.Length)];
                input.ReadExactly(bytes);
                if (input.ReadByte() != -1) throw new IOException("Configuration changed during inspection.");
                var json = System.Text.Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
                config = JsonSerializer.Deserialize<LauncherConfig>(json, JsonFiles.Options)
                    ?? throw new InvalidDataException("Missing configuration.");
            }
            else if (args.Length != 1)
                throw new InvalidDataException("Unsupported probe arguments.");

            if (config.SchemaVersion is < 1 or > 3 || config.DeploymentMode != "portable" ||
                config.Performance is null || config.Performance.ResumeCacheBytes is < 0 or > LauncherSecurityConfig.MaximumResumeCacheBytes)
                throw new InvalidDataException("Expected a supported portable configuration and cache budget.");
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                schemaVersion = 1,
                version = LauncherBuildInfo.Version,
                platform = LauncherBuildInfo.Platform,
                edition = LauncherBuildInfo.Edition.ToString(),
                enrollmentWizardVersion = 1,
                defaultResumeCacheBytes = ResumeCache.DefaultPortableBudget,
                resumeCacheBytes = ResumeCache.EffectiveBudget(config),
                resumeCacheSource = config.Performance.ResumeCacheBytes is null ? "default" : "configured"
            }, JsonFiles.Options));
            return 0;
        }
        catch (PortableConfigurationReadTimeoutException error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
        catch (PortableAdoptionJournalAccessException error)
        {
            var guidance = LauncherGuidance.For(error);
            Console.Error.WriteLine($"{guidance.Message} {guidance.NextAction}");
            return 1;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            Console.Error.WriteLine("Portable install probe failed. Check the Linux x64 build and the portable configuration.");
            return 1;
        }
    }
}
