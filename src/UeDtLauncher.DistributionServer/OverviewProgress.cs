using System.Diagnostics;

namespace UeDtLauncher.Distribution;

internal sealed class OverviewProgress(TextWriter output, bool terminal) : IDisposable
{
    private readonly Stopwatch elapsed = Stopwatch.StartNew();
    private int total;
    private int completed;
    private bool pendingLine;

    internal void Start(int steps, string label)
    {
        total = steps;
        Write(1, label);
    }

    internal void Complete(string label)
    {
        completed++;
        Write(completed, label);
    }

    private void Write(int step, string label)
    {
        var line = $"[{step}/{total}] {completed * 100 / total,3}% · {elapsed.Elapsed.TotalSeconds:F1}초 · {label}";
        if (terminal)
        {
            output.Write("\r\u001b[2K" + line);
            pendingLine = true;
        }
        else output.WriteLine(line);
        output.Flush();
    }

    internal void EndLine()
    {
        if (!pendingLine) return;
        output.WriteLine();
        pendingLine = false;
    }

    public void Dispose() => EndLine();
}
