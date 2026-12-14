using Xunit;

namespace UeDtLauncher.Tests;

public class CliArgumentsTests
{
    [Theory]
    [InlineData("--config")]
    [InlineData("--config", "--repair")]
    [InlineData("--config", "-h")]
    [InlineData("--config", "one", "--config", "two")]
    [InlineData("--repair", "--repair")]
    public async Task InvalidSuppliedOptionsFailBeforeIo(params string[] args)
    {
        Assert.Equal(2, await Program.MainAsync(["run", .. args]));
    }

    [Fact]
    public void ValidAndUnknownOptionsKeepLegacyBehavior()
    {
        string[] args = ["--config", "path with spaces.json", "--future-option", "value", "--repair"];
        CliArguments.Validate(args, ["--config"]);
        Assert.Equal("path with spaces.json", CliArguments.Get(args, "--config"));
        Assert.Null(CliArguments.Get(args, "--output"));
    }

    [Fact]
    public void HelpSeparatesCurrentAndCompatibilityCommands()
    {
        using var output = new StringWriter();
        Program.PrintHelp(output);
        var text = output.ToString();
        var current = text.IndexOf("Current commands (distribution server mode)", StringComparison.Ordinal);
        var legacy = text.IndexOf("Compatibility commands (static Manifest/Catalog mode)", StringComparison.Ordinal);
        Assert.True(current >= 0 && legacy > current);
        var groups = new[] { "설치·실행", "점검·복구", "패키지·배포", "고급 명령" }
            .Select(title => text.IndexOf(title, StringComparison.Ordinal)).ToArray();
        Assert.All(groups, index => Assert.InRange(index, current + 1, legacy - 1));
        Assert.Equal(groups.OrderBy(index => index), groups);
        Assert.InRange(text.IndexOf("  run [--config", StringComparison.Ordinal), groups[0] + 1, groups[1] - 1);
        Assert.InRange(text.IndexOf("  doctor [--config", StringComparison.Ordinal), groups[1] + 1, groups[2] - 1);
        Assert.Equal(2, text.Split("  run [--config", StringSplitOptions.None).Length);
        Assert.Contains("upload project-init --output demo.project.json", text);
        Assert.Contains("upload --profile upload.profile.json --project-profile demo.project.json", text);
        Assert.Contains("release-metadata --project-profile demo.project.json", text);
        foreach (var command in new[] { "generate-manifest", "update-catalog", "list-releases", "generate-nginx-acl", "sign-manifest", "publish-release", "service" })
            Assert.True(text.IndexOf("  " + command + " ", StringComparison.Ordinal) > legacy);
    }
}
