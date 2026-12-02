using UeDtLauncher.Distribution;
using Xunit;

namespace UeDtLauncher.Tests;

public sealed class OperationsConsolePresentationTests
{
    [Fact]
    public async Task TerminalWrapsWideTextWithoutDroppingLongIdentifiers()
    {
        using var output = new StringWriter();
        using var terminal = new OperationsConsoleWriter(output);
        var id = new string('a', 170);
        var korean = string.Concat(Enumerable.Repeat("한글", 45));
        var combined = "x" + "\u0301";
        await terminal.WriteLineAsync(id);
        await terminal.WriteLineAsync(korean + combined);

        var lines = output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.All(lines, line => Assert.InRange(OperationsConsoleTables.DisplayWidth(line), 1, 80));
        Assert.Equal(id + korean + combined, string.Concat(lines));
        Assert.EndsWith(combined, lines[^1]);
    }
}
