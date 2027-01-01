using System.Globalization;
using System.Text;

namespace CreoMcp.Core.Names;

/// <summary>
/// Matches a name the AI typed against names Creo gave. Company templates use accented names (saved views FELüL,
/// ELöL, HáTUL seen live on Hungarian parts) that the AI often types without the accent.
/// </summary>
public static class NameMatch
{
    /// <summary>
    /// The candidate equal to wanted ignoring case; else the only candidate equal ignoring case and accents;
    /// else null.
    /// </summary>
    public static string? Find(IEnumerable<string> candidates, string wanted)
    {
        var list = candidates.ToList();
        var exact = list.FirstOrDefault(c => string.Equals(c, wanted, StringComparison.OrdinalIgnoreCase));
        if (exact is not null) return exact;
        var plain = StripAccents(wanted);
        var loose = list.Where(c => string.Equals(StripAccents(c), plain, StringComparison.OrdinalIgnoreCase)).ToList();
        return loose.Count == 1 ? loose[0] : null;
    }

    public static string StripAccents(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark) sb.Append(ch);
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }
}
