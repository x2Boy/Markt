using Markt.Identification;
using Xunit;

public class FilenameParserTests
{
    [Theory]
    [InlineData("Interstellar.2014.1080p.BluRay.x265.mkv", MediaKind.Movie, "Interstellar", 2014)]
    [InlineData("The.Lord.of.the.Rings.2001.Extended.Edition.mkv", MediaKind.Movie, "The Lord of the Rings", 2001)]
    [InlineData("Blade.Runner.2049.2017.2160p.mkv", MediaKind.Movie, "Blade Runner 2049", 2017)]
    [InlineData("2012.2009.1080p.BluRay.mkv", MediaKind.Movie, "2012", 2009)]
    [InlineData("1917.2019.720p.mkv", MediaKind.Movie, "1917", 2019)]
    [InlineData("Am\u00e9lie.2001.mkv", MediaKind.Movie, "Am\u00e9lie", 2001)]
    [InlineData("Interstellar (2014).mkv", MediaKind.Movie, "Interstellar", 2014)]
    public void Movies(string file, MediaKind kind, string title, int year)
    {
        var p = FilenameParser.Parse(file);
        Assert.Equal(kind, p.Kind);
        Assert.Equal(title, p.Title);
        Assert.Equal(year, p.Year);
        Assert.Empty(p.Episodes);
    }

    [Theory]
    [InlineData("Breaking.Bad.S01E03.720p.WEB-DL.mkv", "Breaking Bad", 1, 3)]
    [InlineData("Killing.Eve.S03E01.1080p.BluRay.mp4", "Killing Eve", 3, 1)]
    [InlineData("Killing.Eve.S03E03.720p.BluRay.mp4", "Killing Eve", 3, 3)]
    [InlineData("Show.1x05.mkv", "Show", 1, 5)]
    [InlineData("Some Show Season 2 Episode 7.mkv", "Some Show", 2, 7)]
    public void Episodes(string file, string title, int season, int episode)
    {
        var p = FilenameParser.Parse(file);
        Assert.Equal(MediaKind.Episode, p.Kind);
        Assert.Equal(title, p.Title);
        Assert.Equal(season, p.Season);
        Assert.Equal(new[] { episode }, p.Episodes.ToArray());
    }

    [Fact]
    public void Multi_episode_files()
    {
        Assert.Equal(new[] { 1, 2 }, FilenameParser.Parse("Game.of.Thrones.S01E01E02.mkv").Episodes.ToArray());
        Assert.Equal(new[] { 1, 2, 3 }, FilenameParser.Parse("Show.S01E01-E03.mkv").Episodes.ToArray());
    }

    [Fact]
    public void Show_year_is_kept_but_not_in_title()
    {
        var p = FilenameParser.Parse("Doctor.Who.2005.S01E01.mkv");
        Assert.Equal("Doctor Who", p.Title);
        Assert.Equal(2005, p.Year);
        Assert.Equal(MediaKind.Episode, p.Kind);
    }

    [Theory]
    [InlineData("movie_final_02.mp4")]
    [InlineData("123456.avi")]
    [InlineData("video.mkv")]
    public void Generic_names_are_flagged_and_unknown(string file)
    {
        var p = FilenameParser.Parse(file);
        Assert.True(p.TitleIsGeneric);
        Assert.Equal(MediaKind.Unknown, p.Kind);
    }

    [Fact]
    public void Release_tags_are_extracted()
    {
        var p = FilenameParser.Parse("Interstellar.2014.1080p.BluRay.x265.mkv");
        Assert.Equal("1080p", p.Release.Resolution);
        Assert.Equal("BluRay", p.Release.Source);
        Assert.Equal("x265", p.Release.Codec);
        Assert.Equal("Extended Edition",
            FilenameParser.Parse("The.Lord.of.the.Rings.2001.Extended.Edition.mkv").Release.Edition);
    }

    [Fact]
    public void Title_without_year_stops_at_first_release_tag()
    {
        var p = FilenameParser.Parse("Some.Movie.1080p.BluRay.x264.mkv");
        Assert.Equal("Some Movie", p.Title);
        Assert.Null(p.Year);
    }

    [Fact]
    public void Bare_year_that_may_be_part_of_title_offers_alternate()
    {
        var p = FilenameParser.Parse("Wonder.Woman.1984.1080p.mkv");
        Assert.Equal("Wonder Woman", p.Title);
        Assert.Contains("Wonder Woman 1984", p.AlternateTitles);
        Assert.Empty(FilenameParser.Parse("Interstellar (2014).mkv").AlternateTitles);
    }

    [Fact]
    public void External_ids_are_extracted()
    {
        var p = FilenameParser.Parse("Interstellar.2014.tt0816692.mkv");
        Assert.Equal("tt0816692", p.ImdbId);
        Assert.Equal("Interstellar", p.Title);
        Assert.Equal(157336, FilenameParser.Parse("Interstellar (2014) {tmdb-157336}.mkv").TmdbId);
    }

    [Fact]
    public void Leading_fansub_group_tag_is_removed()
    {
        Assert.Equal("Some Show", FilenameParser.Parse("[Group] Some.Show.S01E02.mkv").Title);
    }

    [Fact]
    public void Folder_hints_for_movie()
    {
        var p = FilenameParser.Parse("movie.mkv", new[] { "Interstellar (2014)", "Movies" });
        Assert.Equal("Interstellar", p.FolderTitle);
        Assert.Equal(2014, p.FolderYear);
    }

    [Fact]
    public void Folder_hints_for_tv()
    {
        var p = FilenameParser.Parse("episode.mkv", new[] { "Season 01", "Breaking Bad", "TV Shows" });
        Assert.Equal("Breaking Bad", p.FolderTitle);
        Assert.Equal(1, p.FolderSeason);
    }

    [Fact]
    public void Path_in_input_is_ignored()
    {
        Assert.Equal("Interstellar", FilenameParser.Parse(@"D:\Movies\Interstellar.2014.mkv").Title);
    }

    [Theory]
    [InlineData("Schindler's List", "schindlers list")]
    [InlineData("Am\u00e9lie", "amelie")]
    [InlineData("Tom & Jerry", "tom and jerry")]
    [InlineData("Spider-Man: Homecoming", "spider man homecoming")]
    public void Normalizer(string input, string expected) =>
        Assert.Equal(expected, TitleNormalizer.Normalize(input));
}
