using Markt.Core;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace Markt.App;

/// <summary>Draws a QR code (see <see cref="QrCode"/>) as black rectangles on a white square, scaled to the size asked for.</summary>
internal static class QrImage
{
    public static FrameworkElement Create(string text, double size = 170)
    {
        var modules = QrCode.Encode(text);
        var n = modules.GetLength(0);
        const int quiet = 4;                                   // the blank border a scanner needs
        var canvas = new Canvas { Width = n + quiet * 2, Height = n + quiet * 2, Background = new SolidColorBrush(Colors.White) };
        var black = new SolidColorBrush(Colors.Black);

        for (var y = 0; y < n; y++)
        {
            for (var x = 0; x < n; x++)
            {
                if (!modules[y, x]) continue;
                var start = x;
                while (x + 1 < n && modules[y, x + 1]) x++;     // one rectangle per run of dark modules
                var run = new Rectangle { Width = x - start + 1.04, Height = 1.04, Fill = black };
                Canvas.SetLeft(run, start + quiet);
                Canvas.SetTop(run, y + quiet);
                canvas.Children.Add(run);
            }
        }
        return new Viewbox { Width = size, Height = size, Child = canvas, HorizontalAlignment = HorizontalAlignment.Left };
    }
}
