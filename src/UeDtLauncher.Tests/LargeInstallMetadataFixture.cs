namespace UeDtLauncher.Tests;

internal static class LargeInstallMetadataFixture
{
    internal static List<string> AddedPaths() =>
        Enumerable.Range(0, 20_000).Select(index =>
            $"Game/Content/World/ExampleAssets/Environment/Textures/Asset_{index:D5}.uasset").ToList();
}
