using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;

namespace Markt.App;

/// <summary>
/// Real glass for cards that sit on top of a picture (the Dashboard's controls). The picture behind the card is sampled
/// by the compositor's backdrop brush, so the card does not merely tint what is behind it: it shows it, and magnifies it
/// the way a thick pane does.
///
/// What it is not: a bend. True edge refraction needs a displacement-map effect, and Windows App SDK has none of its own
/// while Win2D's effects are refused by Compositor.CreateEffectFactory ("Unsupported effect type", see
/// docs/GLASS.md). A uniform magnification is what is left without writing our own renderer, and unlike a tint it moves
/// with the video and with the poster.
/// </summary>
internal static class GlassCards
{
    /// <summary>Corner radius of the cards this is used on (SettingRow uses 8).</summary>
    private const float Radius = 8f;

    /// <summary>How much the picture is enlarged inside the card. A lens, not a window: keep it small.</summary>
    private const float Zoom = 1.10f;

    /// <summary>Puts the magnified picture behind <paramref name="host"/>'s content, clipped to its rounded corners.</summary>
    public static void Apply(FrameworkElement host)
    {
        var visual = ElementCompositionPreview.GetElementVisual(host);
        var compositor = visual.Compositor;

        // The clip goes on an unscaled container: a scaled visual scales its own clip too, and the glass would then
        // hang over the card's edges. Only the picture inside is enlarged.
        var container = compositor.CreateContainerVisual();
        container.RelativeSizeAdjustment = Vector2.One;

        var sprite = compositor.CreateSpriteVisual();
        sprite.Brush = compositor.CreateBackdropBrush();
        sprite.RelativeSizeAdjustment = Vector2.One;
        sprite.Scale = new Vector3(Zoom, Zoom, 1f);
        sprite.CenterPoint = Centre(host);
        container.Children.InsertAtTop(sprite);

        var geometry = compositor.CreateRoundedRectangleGeometry();
        geometry.Size = SizeOf(host);
        geometry.CornerRadius = new Vector2(Radius, Radius);
        container.Clip = compositor.CreateGeometricClip(geometry);

        host.SizeChanged += (_, e) =>
        {
            geometry.Size = new Vector2(Math.Max(1f, (float)e.NewSize.Width), Math.Max(1f, (float)e.NewSize.Height));
            sprite.CenterPoint = new Vector3((float)e.NewSize.Width / 2f, (float)e.NewSize.Height / 2f, 0f);
        };

        ElementCompositionPreview.SetElementChildVisual(host, container);

        Report("applied", $"size={SizeOf(host)} zoom={Zoom}");
    }

    /// <summary>Removes the glass picture (card goes back to the plain frosted brush).</summary>
    public static void Remove(FrameworkElement host) => ElementCompositionPreview.SetElementChildVisual(host, null!);

    private static Vector3 Centre(FrameworkElement host)
    {
        var size = SizeOf(host);
        return new Vector3(size.X / 2f, size.Y / 2f, 0f);
    }

    private static Vector2 SizeOf(FrameworkElement host) =>
        new(Math.Max(1f, (float)host.ActualWidth), Math.Max(1f, (float)host.ActualHeight));

    /// <summary>One line per attempt in %LOCALAPPDATA%\Markt\glass-diag.txt: this either works or silently falls back.</summary>
    public static void Report(string what, string detail)
    {
        try
        {
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Markt");
            Directory.CreateDirectory(folder);
            File.AppendAllText(Path.Combine(folder, "glass-diag.txt"),
                $"{DateTime.Now:u} {what}: {detail}{Environment.NewLine}");
        }
        catch (Exception) { }
    }

    public static void Report(Exception ex) => Report("failed", $"{ex.GetType().Name}: {ex.Message.Replace(Environment.NewLine, " ")}");
}
