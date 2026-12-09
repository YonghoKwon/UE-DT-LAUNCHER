namespace UeDtLauncher;

internal static class OperatorPowerShell
{
    private static readonly Lazy<string> Reporter = new(() =>
    {
        using var stream = typeof(OperatorPowerShell).Assembly.GetManifestResourceStream("UeDtLauncher.OperatorError.ps1")!;
        using var reader = new StreamReader(stream);
        return "$writeUedtError = {\n" + reader.ReadToEnd() + "}";
    });

    internal static string FailureReporter => Reporter.Value;
}
