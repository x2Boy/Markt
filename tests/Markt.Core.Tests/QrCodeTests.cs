using Markt.Core;
using Xunit;

namespace Markt.Core.Tests;

public class QrCodeTests
{
    [Theory]
    [InlineData("x", 21)]                                              // version 1
    [InlineData("https://trakt.tv/activate", 25)]                      // version 2
    [InlineData("0x9B54527D4939B8Efe72EE9cF876bbba553C493D1", 29)]     // version 3
    public void The_size_follows_the_text(string text, int size)
    {
        var m = QrCode.Encode(text);
        Assert.Equal(size, m.GetLength(0));
        Assert.Equal(size, m.GetLength(1));
    }

    [Fact]
    public void The_three_finder_squares_and_the_timing_lines_are_in_place()
    {
        var m = QrCode.Encode("https://trakt.tv/activate");
        var n = m.GetLength(0);
        foreach (var (x0, y0) in new[] { (0, 0), (n - 7, 0), (0, n - 7) })
        {
            Assert.True(m[y0, x0] && m[y0 + 6, x0 + 6] && m[y0 + 3, x0 + 3]);   // corner and centre are dark
            Assert.False(m[y0 + 1, x0 + 1]);                                      // the ring inside is light
        }
        for (var i = 8; i < n - 8; i++)
        {
            Assert.Equal(i % 2 == 0, m[6, i]);
            Assert.Equal(i % 2 == 0, m[i, 6]);
        }
    }

    [Fact]
    public void Text_that_is_too_long_is_refused()
    {
        Assert.Throws<ArgumentException>(() => QrCode.Encode(new string('a', 300)));
    }
}
