using System.Globalization;
using System.Text;

namespace UeDtLauncher.Distribution;

internal sealed class OperationsConsoleWriter(TextWriter terminal) : TextWriter
{
    private const int Columns = 80;

    public override Encoding Encoding => terminal.Encoding;

    public override void Flush() => terminal.Flush();

    public override void WriteLine() => terminal.WriteLine();

    public override Task WriteLineAsync(string? value)
    {
        WriteLine(value);
        return Task.CompletedTask;
    }

    public override void WriteLine(string? value)
    {
        foreach (var line in (value ?? "").ReplaceLineEndings("\n").Split('\n'))
            WriteCells(line);
    }

    private void WriteCells(string line)
    {
        var elements = StringInfo.GetTextElementEnumerator(line);
        var buffer = new StringBuilder();
        var cells = 0;
        while (elements.MoveNext())
        {
            var element = elements.GetTextElement();
            var text = element.Any(char.IsControl) ? " " : element;
            var width = OperationsConsoleTables.GraphemeWidth(text);
            if (cells + width > Columns)
            {
                terminal.WriteLine(buffer.ToString());
                buffer.Clear();
                cells = 0;
            }
            buffer.Append(text);
            cells += width;
        }
        terminal.WriteLine(buffer.ToString());
    }
}
