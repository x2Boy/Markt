using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Markt.App;

/// <summary>
/// The round logo of each coin, from the pictures in Assets\Coins (copied next to the program). Every logo is cropped to its disc
/// and shown at exactly the same size; the EVM family (Ethereum, Base, BNB Chain) overlap each other, Ethereum in front.
/// </summary>
internal static class CoinIcon
{
    private static Image Logo(string file, double size)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", "Coins", file + ".png");
        var image = new Image { Width = size, Height = size, Stretch = Stretch.Uniform };
        try { if (File.Exists(path)) image.Source = new BitmapImage(new Uri(path)) { DecodePixelWidth = 128, DecodePixelHeight = 128 }; }
        catch (Exception) { /* a missing picture only leaves an empty space */ }
        return image;
    }

    public static FrameworkElement For(string coin, double size = 34)
    {
        if (coin == "evm")
        {
            // left to right: Ethereum, Base, BNB; drawn from the back so each one covers the next one's edge
            var step = size * 0.72;
            var trio = new Grid { Width = size + step * 2, Height = size, VerticalAlignment = VerticalAlignment.Center };
            var order = new[] { ("bnb", 2), ("base", 1), ("eth", 0) };
            foreach (var (file, slot) in order)
            {
                var logo = Logo(file, size);
                logo.HorizontalAlignment = HorizontalAlignment.Left;
                logo.Margin = new Thickness(step * slot, 0, 0, 0);
                trio.Children.Add(logo);
            }
            return trio;
        }
        var single = new Grid { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
        single.Children.Add(Logo(coin, size));
        return single;
    }
}
