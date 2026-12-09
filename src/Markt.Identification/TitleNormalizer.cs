using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Markt.Identification;

/// <summary>Canonical form used for comparing titles: lowercase, no accents, no punctuation.</summary>
public static class TitleNormalizer
{
    public static string Normalize(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        var sb = new StringBuilder(s.Length);
        foreach (var c in s.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue; // drop accents
            if (c is '\'' or '\u2019') continue;                                                   // Schindler's -> schindlers
            if (c == '&') sb.Append(" and ");
            else if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
            else sb.Append(' ');
        }
        return Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
    }
}
