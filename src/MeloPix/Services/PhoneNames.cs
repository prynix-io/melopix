using System.Globalization;

namespace MeloPix.Services;

/// <summary>
/// The phone files names by the first level of their sort order, which ignores case, accents and Thai tone marks. Two
/// spellings that match there are one artist to it, and the last one sent renames the artist for every song.
/// </summary>
public static class PhoneNames
{
    public static readonly StringComparer SameGroup = StringComparer.Create(CultureInfo.GetCultureInfo("th-TH"),
        CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace | CompareOptions.NumericOrdering);

    /// <summary>The spelling already in use that <paramref name="name"/> would overwrite, or null.</summary>
    public static string? OtherSpelling(string name, IEnumerable<string> known)
    {
        List<string> same = known.Where(k => k.Trim() != "" && SameGroup.Equals(k.Trim(), name.Trim())).ToList();
        return same.Contains(name) ? null : same.FirstOrDefault();
    }
}
