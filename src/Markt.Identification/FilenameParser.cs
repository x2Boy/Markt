using System.Globalization;
using System.Text.RegularExpressions;

namespace Markt.Identification;

/// <summary>
/// Extracts title, year, season/episode, external IDs and release tags from messy file names.
/// Pure function, no I/O, never sends anything anywhere. Known limitation: dots are treated as
/// spaces, so titles like "S.H.I.E.L.D." come out as "S H I E L D" (the matcher compensates by
/// comparing normalized titles).
/// </summary>
public static class FilenameParser
{
    private const RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".avi", ".mov", ".wmv", ".m4v", ".mpg", ".mpeg", ".ts", ".m2ts", ".webm", ".flv", ".divx", ".ogm"
    };

    private static readonly Regex ImdbRx = new(@"\btt\d{7,9}\b", O);
    private static readonly Regex TmdbRx = new(@"tmdb(?:id)?[-=](\d+)", O);
    private static readonly Regex LeadingGroupRx = new(@"^\s*\[[^\]]*\]\s*", O);

    private static readonly Regex SxxExxRx = new(
        @"\bS(?<s>\d{1,2})[ ]?E(?<e>\d{1,3})(?<more>(?:-?E\d{1,3}|-\d{1,3}(?![\dpik]))*)", O);
    private static readonly Regex MoreRx = new(@"(?<dash>-?)E?(?<n>\d{1,3})", O);
    private static readonly Regex NxMRx = new(@"\b(?<s>\d{1,2})x(?<e>\d{2,3})\b", O);
    private static readonly Regex SeasonEpisodeWordsRx = new(@"\bSeason[ ]?(?<s>\d{1,2})[ -]*Episode[ ]?(?<e>\d{1,3})\b", O);
    private static readonly Regex EpisodeOnlyRx = new(@"\b(?:Episode|Ep)[ ]?(?<e>\d{1,3})\b", O);

    private static readonly Regex YearRx = new(@"(?<!\d)(?<y>(?:19|20)\d{2})(?!\d)", O);

    private static readonly Regex ResolutionRx = new(@"\b(?:2160p|1440p|1080[pi]|720p|576p|480p|4k|uhd)\b", O);
    private static readonly Regex SourceRx = new(@"\b(?:blu[ -]?ray|bdrip|brrip|web[ -]?dl|web[ -]?rip|hdtv|dvdrip|hdrip|remux)\b", O);
    private static readonly Regex CodecRx = new(@"\b(?:x ?26[45]|h ?26[45]|hevc|avc|xvid|divx|av1)\b", O);
    private static readonly Regex EditionRx = new(
        @"\b(?:extended(?: edition| cut)?|director'?s cut|unrated|theatrical(?: cut)?|remastered|imax|final cut|uncut)\b", O);
    private static readonly Regex OtherTagRx = new(@"\b(?:aac|dts|ac3|atmos|truehd|10 ?bit|hdr10?|repack|proper|multi|dual)\b", O);
    private static readonly Regex[] TagRegexes = { ResolutionRx, SourceRx, CodecRx, EditionRx, OtherTagRx };

    private static readonly Regex BracketRx = new(@"\[[^\]]*\]|\{[^}]*\}|\([^)]*\)", O);
    private static readonly Regex SeasonFolderRx = new(@"^(?:season|series|s)[ ._-]?(?<s>\d{1,2})$", O);
    private static readonly Regex GenericRx = new(
        @"^(?:movie|video|film|vid|untitled|new|copy|clip|recording|screen recording|episode|img|dsc|pxl|mvi|mov|final|test|sample)(?: (?:final|copy|new|\d+))*$", O);

    private static readonly HashSet<string> ContainerFolders = new(StringComparer.Ordinal)
    {
        "movies", "movie", "films", "film", "tv shows", "tv", "series", "shows", "tv series",
        "video", "videos", "downloads", "media", "anime", "documentaries", "my videos"
    };

    public static ParsedMedia Parse(string fileName, IEnumerable<string>? parentFolders = null)
    {
        var name = BaseName(fileName);

        string? imdb = null;
        var im = ImdbRx.Match(name);
        if (im.Success) imdb = im.Value.ToLowerInvariant();

        int? tmdb = null;
        var tm = TmdbRx.Match(name);
        if (tm.Success && int.TryParse(tm.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var tid))
            tmdb = tid;

        var work = name.Replace('.', ' ').Replace('_', ' ');
        work = ImdbRx.Replace(work, " ");
        work = TmdbRx.Replace(work, " ");
        work = LeadingGroupRx.Replace(work, "");

        // 1) Episode markers
        int? season = null;
        var episodes = new List<int>();
        var cut = -1;

        var m = SxxExxRx.Match(work);
        if (m.Success)
        {
            season = Num(m, "s");
            episodes.Add(Num(m, "e"));
            AddMore(m.Groups["more"].Value, episodes);
            cut = m.Index;
        }
        else if ((m = NxMRx.Match(work)).Success)
        {
            season = Num(m, "s");
            episodes.Add(Num(m, "e"));
            cut = m.Index;
        }
        else if ((m = SeasonEpisodeWordsRx.Match(work)).Success)
        {
            season = Num(m, "s");
            episodes.Add(Num(m, "e"));
            cut = m.Index;
        }
        else if ((m = EpisodeOnlyRx.Match(work)).Success)
        {
            episodes.Add(Num(m, "e"));
            cut = m.Index;
        }

        // 2) Year: last plausible year that has title text before it
        var span = cut >= 0 ? work[..cut] : work;
        int? year = null;
        var yearIdx = -1;
        var maxYear = DateTime.UtcNow.Year + 1;
        foreach (Match ym in YearRx.Matches(span))
        {
            var y = int.Parse(ym.Groups["y"].Value, NumberStyles.None, CultureInfo.InvariantCulture);
            if (y > maxYear) continue;                                              // e.g. "Blade Runner 2049"
            if (span[..ym.Index].Trim(' ', '(', '[', '{', '-').Length == 0) continue; // year is the title, e.g. "1917"
            year = y;
            yearIdx = ym.Index;
        }

        // 3) Where does the title end?
        int titleEnd;
        if (yearIdx >= 0) titleEnd = yearIdx;
        else if (cut >= 0) titleEnd = cut;
        else titleEnd = FirstTagIndex(work);

        var title = CleanTitle(work[..titleEnd]);

        var release = new ReleaseInfo(
            FirstValue(ResolutionRx, work),
            FirstValue(SourceRx, work),
            FirstValue(CodecRx, work),
            FirstValue(EditionRx, work));

        // A bare year might really be part of the title ("Wonder Woman 1984"), so offer that as a second search title.
        var alternates = new List<string>();
        var yearInParens = yearIdx > 0 && work[yearIdx - 1] == '(';
        if (year is { } yv && episodes.Count == 0 && title.Length > 0 && !yearInParens)
            alternates.Add($"{title} {yv}");

        var normalized = TitleNormalizer.Normalize(title);
        // A purely numeric title is only "generic" when no separate year was found ("1917.2019" is a real movie).
        var generic = normalized.Length == 0 || (year is null && normalized.All(char.IsDigit)) || GenericRx.IsMatch(normalized);

        MediaKind kind;
        if (episodes.Count > 0) kind = MediaKind.Episode;
        else if (generic) kind = MediaKind.Unknown;
        else if (year is not null || release.Edition is not null) kind = MediaKind.Movie;
        else kind = MediaKind.Unknown;

        var (fTitle, fYear, fSeason) = ParseFolders(parentFolders);

        return new ParsedMedia(kind, title, year, season, episodes, imdb, tmdb, release, generic,
            alternates, fTitle, fYear, fSeason);
    }

    private static (string? Title, int? Year, int? Season) ParseFolders(IEnumerable<string>? folders)
    {
        if (folders is null) return (null, null, null);
        string? title = null;
        int? year = null;
        int? season = null;

        foreach (var raw in folders)
        {
            var f = raw.Trim();
            if (f.Length == 0 || f.EndsWith(':')) continue; // empty or a drive root like "D:"

            var sm = SeasonFolderRx.Match(f);
            if (sm.Success)
            {
                season ??= Num(sm, "s");
                continue;
            }
            if (ContainerFolders.Contains(TitleNormalizer.Normalize(f))) continue;

            var p = Parse(f);
            if (p.TitleIsGeneric || p.Title.Length == 0) continue;
            title = p.Title;
            year = p.Year;
            break;
        }
        return (title, year, season);
    }

    private static string BaseName(string fileName)
    {
        var n = fileName.Replace('\\', '/');
        n = n[(n.LastIndexOf('/') + 1)..];
        var ext = Path.GetExtension(n);
        if (ext.Length > 0 && VideoExtensions.Contains(ext)) n = n[..^ext.Length];
        return n;
    }

    private static int Num(Match m, string group) =>
        int.Parse(m.Groups[group].Value, NumberStyles.None, CultureInfo.InvariantCulture);

    // "-E03" after E01 means a range (E01..E03); "E02" directly after means a second episode.
    private static void AddMore(string more, List<int> episodes)
    {
        foreach (Match t in MoreRx.Matches(more))
        {
            var v = int.Parse(t.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture);
            var prev = episodes[^1];
            if (t.Groups["dash"].Length > 0 && v > prev && v - prev <= 24)
            {
                for (var i = prev + 1; i <= v; i++) episodes.Add(i);
            }
            else
            {
                episodes.Add(v);
            }
        }
    }

    private static int FirstTagIndex(string s)
    {
        var idx = s.Length;
        foreach (var rx in TagRegexes)
        {
            var t = rx.Match(s);
            if (t.Success && t.Index > 0 && t.Index < idx) idx = t.Index;
        }
        return idx;
    }

    private static string? FirstValue(Regex rx, string s)
    {
        var t = rx.Match(s);
        return t.Success ? t.Value : null;
    }

    private static string CleanTitle(string s)
    {
        s = BracketRx.Replace(s, " ");
        s = s.Trim(' ', '-', '\u2013', '\u2014', ',', ':', ';', '(', '[', '{', ')', ']', '}');
        return Regex.Replace(s, @"\s+", " ");
    }
}
