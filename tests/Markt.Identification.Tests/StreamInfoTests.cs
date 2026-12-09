using Markt.Identification;
using Xunit;

public class StreamInfoTests
{
    [Theory]
    [InlineData("http://a/b.mkv", true)]
    [InlineData("HTTPS://a/b.mkv", true)]
    [InlineData(@"D:\a.mkv", false)]
    [InlineData("", false)]
    public void Detects_streams(string input, bool expected) => Assert.Equal(expected, StreamInfo.IsStream(input));

    [Fact]
    public void Splits_url_into_file_and_folders_and_feeds_the_parser()
    {
        var s = StreamInfo.TryParse("http://host.example/dz1/serial/Killing.Eve/s02/Killing.Eve.S02E01.720p.HDTV.SoftSub.mkv?md5=abc&expires=1");
        Assert.NotNull(s);
        Assert.Equal("Killing.Eve.S02E01.720p.HDTV.SoftSub.mkv", s!.FileName);
        Assert.Equal("s02", s.Folders[0]);
        Assert.Equal("Killing.Eve", s.Folders[1]);

        var p = FilenameParser.Parse(s.FileName, s.Folders);
        Assert.Equal("Killing Eve", p.Title);
        Assert.Equal(2, p.Season);
        Assert.Equal(1, p.Episodes[0]);
        Assert.Equal("Killing Eve", p.FolderTitle);
        Assert.Equal(2, p.FolderSeason);
    }

    [Fact]
    public void Percent_escapes_are_decoded_and_queries_dropped()
    {
        var s = StreamInfo.TryParse("https://host.example/m/Some%20Movie%20(2014).mp4?token=SECRET");
        Assert.Equal("Some Movie (2014).mp4", s!.FileName);
    }

    [Fact]
    public void Garbage_returns_null() => Assert.Null(StreamInfo.TryParse("not a url"));
}
