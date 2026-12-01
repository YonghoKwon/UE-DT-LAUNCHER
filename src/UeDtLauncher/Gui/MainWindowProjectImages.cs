using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using SkiaSharp;

namespace UeDtLauncher.Gui;

public sealed partial class MainWindow : Window
{
    private const long MaxHeroSourcePixels = 16L * 1024 * 1024;
    private readonly Dictionary<int, Dictionary<string, Bitmap>> _heroBitmapsByWidth = [];

    private Control Hero(double h)
    {
        var hero = new Grid { Height = h };
        var asset = ProjectVisualResolver.Resolve(_selectedProject, ConfigPath, ProjectVisualKind.Hero);
        hero.Children.Add(ProjectHeroVisual(asset));
        hero.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(LauncherVisualTokens.RadiusHero),
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(230, 9, 27, 57), 0),
                    new GradientStop(Color.FromArgb(135, 15, 42, 86), 0.55),
                    new GradientStop(Color.FromArgb(35, 15, 42, 86), 1)
                }
            }
        });
        hero.Children.Add(new StackPanel { Spacing = 8, Margin = new Thickness(30), VerticalAlignment = VerticalAlignment.Bottom, Children = { Label(_selectedProject.DisplayName, IsDeveloper ? 28 : LauncherVisualTokens.FontProject, Brushes.White, true), Label(IsDeveloper ? $"개발자 모드 · {_config.Environment} · {_config.Channel} · {CurrentPlatform}" : $"운영 안정화 · stable · {CurrentPlatform}", LauncherVisualTokens.FontBody, B("#DCE8FF")), Label(_releaseNotes, LauncherVisualTokens.FontCaption, B("#EDF2FA")) } });
        return hero;
    }

    private Control ProjectHeroVisual(ProjectVisualAsset asset)
    {
        var bitmap = CachedHeroBitmap(asset);
        if (bitmap is not null)
        {
            return new Border
            {
                CornerRadius = new CornerRadius(LauncherVisualTokens.RadiusHero),
                ClipToBounds = true,
                Child = new Image { Source = bitmap, Stretch = Stretch.UniformToFill }
            };
        }

        return BrandedFallback(asset, hero: true);
    }

    private Control ProjectThumbnail(ProjectUiConfig project)
    {
        var asset = ProjectVisualResolver.Resolve(project, ConfigPath, ProjectVisualKind.Thumbnail);
        var bitmap = CachedProjectBitmap(asset);
        if (bitmap is not null)
        {
            return new Border
            {
                Width = 54,
                Height = 54,
                CornerRadius = new CornerRadius(LauncherVisualTokens.RadiusControl),
                ClipToBounds = true,
                Child = new Image { Source = bitmap, Stretch = Stretch.UniformToFill }
            };
        }

        var fallback = BrandedFallback(asset, hero: false);
        fallback.Width = 54;
        fallback.Height = 54;
        return fallback;
    }

    private Border BrandedFallback(ProjectVisualAsset asset, bool hero)
    {
        var initials = Label(asset.Initials,
            hero ? LauncherVisualTokens.FontProject : LauncherVisualTokens.FontSection, Brushes.White, true);
        initials.TextWrapping = TextWrapping.NoWrap;
        initials.HorizontalAlignment = HorizontalAlignment.Center;
        initials.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetAutomationId(initials, "project-name-initials");

        var tile = new Border
        {
            CornerRadius = new CornerRadius(hero ? LauncherVisualTokens.RadiusHero : LauncherVisualTokens.RadiusControl),
            Background = LauncherVisualTokens.Brush(LauncherVisualTokens.ProjectTileColor(asset.FallbackVariant, HighContrast)),
            BorderBrush = LauncherVisualTokens.Brush(LauncherVisualTokens.BorderColor(IsDeveloper, HighContrast)),
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Child = initials
        };
        AutomationProperties.SetAccessibilityView(tile, AccessibilityView.Raw);
        return tile;
    }

    private Bitmap? CachedProjectBitmap(ProjectVisualAsset asset)
    {
        if (!asset.HasImage || asset.ResolvedPath is null) return null;
        var size = ThumbnailDecodePixels(54);
        var key = ThumbnailCacheKey(asset.ResolvedPath, size, size);
        if (_projectVisualCache.TryGetValue(key, out var cached)) return cached;
        var bitmap = DecodeProjectBitmap(asset.ResolvedPath, size, size);
        if (bitmap is not null) _projectVisualCache.Add(key, bitmap);
        return bitmap;
    }

    private int ThumbnailDecodePixels(int dip) => (int)Math.Ceiling(dip * Math.Clamp(PresentationWindow.RenderScaling, 1, 2));

    private static string ThumbnailCacheKey(string path, int width, int height) => $"{path}\0{width}\0{height}";

    private Bitmap? CachedHeroBitmap(ProjectVisualAsset asset)
    {
        if (asset.ResolvedPath is not { } path) return null;
        var maxWidth = PresentationWindow.RenderScaling switch
        {
            <= 1 => 960,
            <= 1.25 => 1200,
            <= 1.5 => 1440,
            _ => 1920
        };
        if (!_heroBitmapsByWidth.TryGetValue(maxWidth, out var cache))
        {
            cache = new(StringComparer.OrdinalIgnoreCase);
            _heroBitmapsByWidth.Add(maxWidth, cache);
        }
        if (cache.TryGetValue(path, out var cached)) return cached;
        var bitmap = DecodeProjectBitmap(path, maxWidth, maxWidth * 9 / 16);
        if (bitmap is not null) cache.Add(path, bitmap);
        return bitmap;
    }

    private static Bitmap? DecodeProjectBitmap(string path, int maxWidth, int maxHeight)
    {
        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length > ProjectVisualResolver.MaxAssetBytes) return null;
            SKImageInfo dimensions;
            using (var codec = SKCodec.Create(new SKManagedStream(stream, false)))
            {
                if (codec is null) return null;
                dimensions = codec.Info;
            }
            if (dimensions.Width <= 0 || dimensions.Height <= 0 ||
                (long)dimensions.Width * dimensions.Height > MaxHeroSourcePixels)
                return null;

            stream.Position = 0;
            var widthScale = (double)maxWidth / dimensions.Width;
            var heightScale = (double)maxHeight / dimensions.Height;
            // Avalonia floors the opposite axis when preserving the aspect ratio.
            if (Math.Min(widthScale, heightScale) * Math.Min(dimensions.Width, dimensions.Height) < 1)
                return null;
            return widthScale >= 1 && heightScale >= 1 ? new Bitmap(stream)
                : widthScale <= heightScale ? Bitmap.DecodeToWidth(stream, maxWidth)
                : Bitmap.DecodeToHeight(stream, maxHeight);
        }
        catch
        {
            return null;
        }
    }


}
