namespace Markt.PotPlayer;

public static class PotPlayerTitle
{
    /// <summary>"Show.S01E01.mkv - PotPlayer" -> "Show.S01E01.mkv". Returns "" if nothing is playing.</summary>
    public static string Strip(string? windowTitle)
    {
        if (string.IsNullOrWhiteSpace(windowTitle)) return "";
        var s = windowTitle.Trim();
        var i = s.LastIndexOf(" - PotPlayer", StringComparison.OrdinalIgnoreCase);
        s = (i > 0 ? s[..i] : s).Trim();
        return string.Equals(s, "PotPlayer", StringComparison.OrdinalIgnoreCase) ? "" : s;
    }
}
