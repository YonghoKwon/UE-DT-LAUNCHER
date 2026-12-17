namespace UeDtLauncher.Gui;

internal static class RemovalDialogText
{
    // Removal diagnostics can include paths before or after the reason, then
    // operation identifiers and timestamps. The details list keeps that text.
    internal static string BlockReason(string diagnostic)
    {
        var lineBreak = diagnostic.IndexOf('\n');
        var reason = (lineBreak < 0 ? diagnostic : diagnostic[..lineBreak]).Trim();
        var separator = reason.LastIndexOf(" · ", StringComparison.Ordinal);
        if (separator >= 0 && Path.IsPathFullyQualified(reason[..separator]))
            return reason[(separator + 3)..];

        for (var end = reason.IndexOf(". ", StringComparison.Ordinal); end >= 0;
             end = reason.IndexOf(". ", end + 2, StringComparison.Ordinal))
            if (Path.IsPathFullyQualified(reason[(end + 2)..]))
                return reason[..(end + 1)];

        return reason;
    }
}
