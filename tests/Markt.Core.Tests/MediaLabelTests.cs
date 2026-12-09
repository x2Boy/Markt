using Markt.Core;
using Markt.Trakt;
using Xunit;

public class MediaLabelTests
{
    [Fact]
    public void Movie_label_has_the_year() =>
        Assert.Equal("Interstellar (2014)", MediaLabel.Of(new MediaIdentity(new MovieTarget(1), "Interstellar", 2014)));

    [Fact]
    public void Episode_label_has_season_episode_and_title() =>
        Assert.Equal("Killing Eve S03E01 - Slowly Slowly Catchy Monkey",
            MediaLabel.Of(new MediaIdentity(new EpisodeTarget(2), "Killing Eve", 2018, 3, 1, "Slowly Slowly Catchy Monkey")));

    [Fact]
    public void Missing_parts_are_left_out()
    {
        Assert.Equal("Something", MediaLabel.Of(new MediaIdentity(new MovieTarget(1), "Something")));
        Assert.Equal("Show S01E02", MediaLabel.Of(new MediaIdentity(new EpisodeTarget(1), "Show", null, 1, 2)));
    }
}
