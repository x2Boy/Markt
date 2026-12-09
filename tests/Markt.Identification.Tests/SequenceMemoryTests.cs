using Markt.Identification;
using Xunit;

public class SequenceMemoryTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 13, 12, 0, 0, TimeSpan.Zero);
    private static readonly EpisodeRef S3E1 = new("trakt:1", "Killing Eve", 3, 1);

    [Fact]
    public void Suggests_next_episode_in_same_folder()
    {
        var m = new SequenceMemory();
        m.Remember(@"D:\Video", S3E1, Now);
        var s = m.SuggestNext(@"d:\video", Now.AddMinutes(50));
        Assert.NotNull(s);
        Assert.Equal(2, s!.Primary.Episode);
        Assert.Equal(3, s.Primary.Season);
        Assert.Equal(4, s.Alternate.Season);
        Assert.Equal(1, s.Alternate.Episode);
    }

    [Fact]
    public void No_suggestion_for_other_folders_or_stale_memory()
    {
        var m = new SequenceMemory();
        m.Remember(@"D:\Video", S3E1, Now);
        Assert.Null(m.SuggestNext(@"D:\Other", Now));
        Assert.Null(m.SuggestNext(@"D:\Video", Now.AddDays(30)));
    }

    [Fact]
    public void Latest_confirmation_wins()
    {
        var m = new SequenceMemory();
        m.Remember(@"D:\Video", S3E1, Now);
        m.Remember(@"D:\Video", S3E1 with { Episode = 4 }, Now.AddHours(1));
        Assert.Equal(5, m.SuggestNext(@"D:\Video", Now.AddHours(2))!.Primary.Episode);
    }

    [Fact]
    public void Folder_key_comes_from_the_file_path() =>
        Assert.Equal(@"D:\Video", SequenceMemory.FolderKey(@"D:\Video\24254.mp4"));
}
