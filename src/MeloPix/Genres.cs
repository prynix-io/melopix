using System.Globalization;
using MeloPix.Services;

namespace MeloPix;

/// <summary>A genre to choose, under the heading it is listed below.</summary>
public sealed record GenreChoice(string Name, string Group)
{
    // Screen readers read this for the row.
    public override string ToString() => Name;
}

/// <summary>
/// The genres offered beside the Genre field. A genre is free text, and Music shows every spelling as a genre of its
/// own, so the spellings already in use come first.
/// </summary>
public static class Genres
{
    /// <summary>Named as Apple Music names them.</summary>
    private static readonly string[] Common =
    [
        "Alternative", "Blues", "C-Pop", "Children's Music", "Classical", "Country", "Dance", "Electronic", "Folk", "Hip-Hop/Rap", "Holiday", "J-Pop",
        "Jazz", "K-Pop", "Latin", "Metal", "Pop", "R&B/Soul", "Reggae", "Rock", "Soundtrack", "Thai Pop", "World",
    ];

    private const CompareOptions Loose = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace | CompareOptions.IgnoreSymbols;
    private static readonly CompareInfo Compare = CultureInfo.GetCultureInfo("th-TH").CompareInfo;

    /// <summary>Lists each genre once: those on the phone, then other ones in the list of songs, then common ones.</summary>
    public static IReadOnlyList<GenreChoice> Choices(IEnumerable<string> onPhone, IEnumerable<string> inList)
    {
        List<string> phone = Distinct(onPhone), list = Distinct(inList).Where(g => !phone.Contains(g, PhoneNames.SameGroup)).ToList();
        // "Kpop" on the phone hides "K-Pop" here, because choosing it would start a second genre for the same music.
        IEnumerable<string> common = Common.Where(c => !phone.Concat(list).Any(g => Compare.Compare(g, c, Loose) == 0));
        return [.. phone.Select(g => new GenreChoice(g, $"Already on {Device.Name}")), .. list.Select(g => new GenreChoice(g, "In this list")),
            .. common.Select(g => new GenreChoice(g, "Common genres"))];
    }

    /// <summary>The choices that contain the text, whatever its case, accents and hyphens.</summary>
    public static IReadOnlyList<GenreChoice> Matching(IReadOnlyList<GenreChoice> choices, string text) =>
        text.Trim() is "" ? choices : choices.Where(c => Compare.IndexOf(c.Name, text.Trim(), Loose) >= 0).ToList();

    public static bool StartsWith(GenreChoice choice, string text) => Compare.IsPrefix(choice.Name, text.Trim(), Loose);

    /// <summary>The listed spelling of what was typed, such as "K-Pop" for "k-pop", or the text as it is.</summary>
    public static string Spelled(IReadOnlyList<GenreChoice> choices, string text) =>
        text.Trim() == "" || choices.Any(c => c.Name == text.Trim()) ? text : choices.FirstOrDefault(c => PhoneNames.SameGroup.Equals(c.Name, text.Trim()))?.Name ?? text;

    private static List<string> Distinct(IEnumerable<string> genres) =>
        genres.Select(g => g.Trim()).Where(g => g != "").Distinct(PhoneNames.SameGroup).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
}
