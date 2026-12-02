using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace UeDtLauncher.Gui;

internal static class LauncherArtwork
{
    internal static WindowIcon WindowIcon() => ReadIcon("Launcher.ico");
    internal static WindowIcon TrayIcon(string state) => ReadIcon("Tray/" + state + ".ico");

    internal static Bitmap Header()
    {
        using var stream = Open("LauncherHeader.png");
        return new Bitmap(stream);
    }

    private static WindowIcon ReadIcon(string file)
    {
        using var stream = Open(file);
        return new WindowIcon(stream);
    }

    private static Stream Open(string file) =>
        AssetLoader.Open(new Uri($"avares://{typeof(LauncherArtwork).Assembly.GetName().Name}/Assets/{file}"));
}
