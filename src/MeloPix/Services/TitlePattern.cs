using System.Text;

namespace MeloPix.Services;

/// <summary>
/// Builds the title the phone shows from a pattern such as "Artist - Title". The field names themselves are the
/// placeholders, so a pattern reads the way its result looks. Music sorts its song list by this title.
/// </summary>
public static class TitlePattern
{
    public const string TitleOnly = "Title";
    public const string ArtistFirst = "Artist - Title";

    public static readonly IReadOnlyList<string> Suggestions =
        [TitleOnly, ArtistFirst, "Title - Artist", "Track Title", "Track Artist - Title", "Album - Track Title"];

    // Longer names first, because "Album" is also the start of "Album Artist". The Thai names are from earlier versions.
    private static readonly (string Name, string Thai, Func<SongInfo, string> Value)[] Fields =
    [
        ("Album Artist", "ศิลปินของอัลบั้ม", s => Known(s.GroupArtist, TagService.UnknownArtist)),
        ("Title", "ชื่อเพลง", BareTitle),
        ("Artist", "ศิลปิน", s => Known(s.Artist, TagService.UnknownArtist)),
        ("Album", "อัลบั้ม", s => Known(s.Album, TagService.UnknownAlbum)),
        ("Track", "แทร็ก", s => s.Track > 0 ? s.Track.ToString("00") : ""),
        ("Year", "ปี", s => s.Year > 0 ? s.Year.ToString() : ""),
    ];

    public static bool IsValid(string pattern) => Parse(pattern).Any(p => p.Value == (Func<SongInfo, string>)BareTitle);

    /// <summary>Rewrites a pattern saved by an earlier version, whose field names were Thai.</summary>
    public static string ToEnglish(string pattern) => Fields.Aggregate(pattern, (text, field) => text.Replace(field.Thai, field.Name));

    /// <summary>A field without a value disappears together with the separator next to it.</summary>
    public static string Apply(string pattern, SongInfo song)
    {
        if (pattern.Trim().Equals(TitleOnly, StringComparison.OrdinalIgnoreCase) || song.Title.Trim() == "") return song.Title;
        var result = new StringBuilder();
        string separator = "";
        bool lastHadValue = true;
        foreach ((string text, Func<SongInfo, string>? field) in Parse(pattern))
        {
            if (field is null) { separator = text; continue; }
            string value = field(song);
            lastHadValue = value != "";
            if (lastHadValue) result.Append(result.Length > 0 || IsOpening(separator) ? separator : "").Append(value);
            separator = "";
        }
        if (lastHadValue) result.Append(separator);
        return result.ToString().Trim();
    }

    private static bool IsOpening(string text) => text.Trim() is "(" or "[" or "\"" or "'";

    private static List<(string Text, Func<SongInfo, string>? Value)> Parse(string pattern)
    {
        var parts = new List<(string, Func<SongInfo, string>?)>();
        var literal = new StringBuilder();
        for (int i = 0; i < pattern.Length;)
        {
            (string name, _, Func<SongInfo, string>? value) = Fields.FirstOrDefault(f => IsWordAt(pattern, i, f.Name));
            if (value is null) { literal.Append(pattern[i++]); continue; }
            if (literal.Length > 0) parts.Add((literal.ToString(), null));
            literal.Clear();
            parts.Add((name, value));
            i += name.Length;
        }
        if (literal.Length > 0) parts.Add((literal.ToString(), null));
        return parts;
    }

    // Whole words only, so that "Subtitle" does not contain a title.
    private static bool IsWordAt(string text, int at, string word)
    {
        int end = at + word.Length;
        return string.Compare(text, at, word, 0, word.Length, StringComparison.OrdinalIgnoreCase) == 0
            && (at == 0 || !char.IsLetter(text[at - 1])) && (end == text.Length || !char.IsLetter(text[end]));
    }

    // Some tags already say "Artist - Title". Adding the artist again would double it.
    private static string BareTitle(SongInfo song)
    {
        string title = song.Title.Trim(), lead = song.Artist.Trim() + " - ";
        return lead.Length > 3 && title.Length > lead.Length && title.StartsWith(lead, StringComparison.OrdinalIgnoreCase)
            ? title[lead.Length..].Trim() : title;
    }

    private static string Known(string text, string unknown) => text.Trim() == unknown ? "" : text.Trim();
}
