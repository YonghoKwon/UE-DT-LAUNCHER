using Xunit;

namespace UeDtLauncher.Tests;

public class NginxAclGeneratorTests
{
    [Fact]
    public void Generate_EmitsPerProjectAllowDenyBlocks()
    {
        var allowlist = new ProjectIpAllowlist
        {
            Projects = new Dictionary<string, List<string>>
            {
                ["m7at10-dt"] = new() { "192.0.2.0/24", "198.51.100.7" },
                ["ue-dt-simulator"] = new() { "192.168.0.0/16" }
            }
        };

        var conf = NginxAclGenerator.Generate(allowlist);

        Assert.Contains("location ~ ^/projects/m7at10-dt/ {", conf);
        Assert.Contains("allow 192.0.2.0/24;", conf);
        Assert.Contains("allow 198.51.100.7;", conf);
        Assert.Contains("location ~ ^/projects/ue-dt-simulator/ {", conf);
        Assert.Contains("allow 192.168.0.0/16;", conf);
        Assert.Contains("deny all;", conf);
        Assert.Contains("try_files $uri =404;", conf);
    }

    [Fact]
    public void Generate_HeaderMentionsFirstLocationPlacement()
    {
        var allowlist = new ProjectIpAllowlist
        {
            Projects = new Dictionary<string, List<string>> { ["p"] = new() { "10.0.0.0/8" } }
        };

        var conf = NginxAclGenerator.Generate(allowlist);

        Assert.Contains("FIRST regex location", conf);
        Assert.Contains(@"\.(json|sig)$", conf);
    }

    [Fact]
    public void Generate_AcceptsCidrWithHostBitsSet()
    {
        var allowlist = new ProjectIpAllowlist
        {
            Projects = new Dictionary<string, List<string>> { ["p"] = new() { "192.0.2.5/24" } }
        };

        var conf = NginxAclGenerator.Generate(allowlist);

        Assert.Contains("allow 192.0.2.5/24;", conf);
    }

    [Fact]
    public void Generate_RejectsInvalidCidr()
    {
        var allowlist = new ProjectIpAllowlist
        {
            Projects = new Dictionary<string, List<string>> { ["p"] = new() { "192.0.2.0/33" } }
        };
        Assert.Throws<ArgumentException>(() => NginxAclGenerator.Generate(allowlist));
    }

    [Fact]
    public void Generate_RejectsEmptyProjectEntries()
    {
        var allowlist = new ProjectIpAllowlist
        {
            Projects = new Dictionary<string, List<string>> { ["p"] = new() }
        };
        Assert.Throws<ArgumentException>(() => NginxAclGenerator.Generate(allowlist));
    }

    [Fact]
    public void Generate_RejectsEmptyAllowlist()
    {
        Assert.Throws<ArgumentException>(() => NginxAclGenerator.Generate(new ProjectIpAllowlist()));
    }

    [Fact]
    public async Task ExampleAllowlistFile_GeneratesValidConfig()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "examples", "project-ip-allowlist.json")))
        {
            dir = Path.GetDirectoryName(dir);
        }
        Assert.NotNull(dir);

        var allowlist = await JsonFiles.ReadAsync<ProjectIpAllowlist>(
            Path.Combine(dir!, "examples", "project-ip-allowlist.json"));
        var conf = NginxAclGenerator.Generate(allowlist);
        Assert.Contains("location ~ ^/projects/sample-dt/ {", conf);
    }
}
