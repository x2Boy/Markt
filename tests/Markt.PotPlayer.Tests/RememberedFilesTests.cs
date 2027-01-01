using Markt.PotPlayer;
using Xunit;

public class RememberedFilesTests
{
    [Fact]
    public void Parses_local_entry()
    {
        var e = RememberedEntry.Parse("132", @"846378=C:\Video\Show.S03E02.1080p.mp4");
        Assert.NotNull(e);
        Assert.Equal(132, e!.Slot);
        Assert.Equal(846378, e.PositionMs);
        Assert.Equal(@"C:\Video\Show.S03E02.1080p.mp4", e.FullPath);
    }

    [Fact]
    public void Keeps_stream_urls_flagged_and_ignores_garbage()
    {
        var url = RememberedEntry.Parse("36", "0=http://host/x.mkv?md5=abc&expires=1");
        Assert.NotNull(url);
        Assert.True(url!.IsStream);
        Assert.False(RememberedEntry.Parse("1", @"0=C:\a.mkv")!.IsStream);
        Assert.Null(RememberedEntry.Parse("abc", @"0=C:\Video\a.mkv"));
        Assert.Null(RememberedEntry.Parse("5", "nonsense"));
    }

    private static RememberedEntry E(int slot, string path) => new(slot, 0, path);

    [Fact]
    public void Resolves_single_match_from_window_title()
    {
        var entries = new[] { E(1, @"C:\Video\Show.S03E01.mp4"), E(2, @"C:\Video\Show.S03E02.mp4") };
        var r = RememberedFiles.Candidates(entries, "Show.S03E02.mp4 - PotPlayer", _ => true);
        Assert.Equal(new[] { @"C:\Video\Show.S03E02.mp4" }, r.ToArray());
    }

    [Fact]
    public void Same_name_in_two_folders_prefers_the_one_that_exists()
    {
        var entries = new[] { E(1, @"C:\Old\a.mkv"), E(2, @"D:\New\a.mkv") };
        var r = RememberedFiles.Candidates(entries, "a.mkv - PotPlayer", p => p.StartsWith("D:"));
        Assert.Equal(new[] { @"D:\New\a.mkv" }, r.ToArray());
    }

    [Fact]
    public void Same_name_nothing_exists_returns_all_so_caller_sees_ambiguity()
    {
        var entries = new[] { E(1, @"C:\Old\a.mkv"), E(2, @"D:\New\a.mkv") };
        Assert.Equal(2, RememberedFiles.Candidates(entries, "a.mkv - PotPlayer", _ => false).Count);
    }

    [Fact]
    public void Nothing_playing_returns_nothing()
    {
        Assert.Empty(RememberedFiles.Candidates(new[] { E(1, @"C:\a.mkv") }, "PotPlayer", _ => true));
    }

    [Fact]
    public void Stream_urls_resolve_by_file_name_and_ignore_the_changing_token()
    {
        var entries = new[]
        {
            E(1, "http://host.example/s/Show.S02E01.mkv?md5=AAA&expires=1"),
            E(2, "http://host.example/s/Show.S02E01.mkv?md5=BBB&expires=2"),
        };
        var r = RememberedFiles.Candidates(entries, "Show.S02E01.mkv - PotPlayer");
        Assert.Single(r);
    }

    [Fact]
    public void Several_matches_are_listed_most_recent_slot_first()
    {
        var entries = new[]
        {
            new RememberedEntry(2, 0, "https://a/x/master.m3u8?t=1"),
            new RememberedEntry(9, 0, "https://b/y/master.m3u8?t=2"),
            new RememberedEntry(5, 0, "https://c/z/master.m3u8?t=3"),
        };
        var r = RememberedFiles.Candidates(entries, "master.m3u8 - PotPlayer", _ => false);
        Assert.Equal(new[] { "https://b/y/master.m3u8?t=2", "https://c/z/master.m3u8?t=3", "https://a/x/master.m3u8?t=1" }, r);
    }

    [Fact]
    public void The_ini_list_is_read_from_its_RememberFiles_section_only()
    {
        var lines = new[] { "[Settings]", "3=5=https://no/x.mkv", "[RememberFiles]", "7=1200=https://host/a/master.m3u8?t=1", "junk", "[Other]", "8=1=https://no/y.mkv" };
        var r = RememberedFiles.ParseIni(lines);
        var e = Assert.Single(r);
        Assert.Equal(7, e.Slot);
        Assert.Equal("https://host/a/master.m3u8?t=1", e.FullPath);
    }

    [Fact]
    public void The_saved_playlist_gives_stream_addresses()
    {
        var lines = new[] { "DAUMPLAYLIST", "playname=1", "1*file*https://host/s/master.m3u8?t=9", "1*title*Show", "2*file*D:\\v\\a.mkv", "3*file*notapath" };
        var r = RememberedFiles.ParsePlaylist(lines);
        Assert.Equal(2, r.Count);
        var found = RememberedFiles.Candidates(r, "master.m3u8 - PotPlayer", _ => false);
        Assert.Equal(new[] { "https://host/s/master.m3u8?t=9" }, found);
    }
}
