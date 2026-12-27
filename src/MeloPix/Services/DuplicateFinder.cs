namespace MeloPix.Services;

/// <summary>Two songs are the same when title and artist match and the lengths differ by at most two seconds.</summary>
public sealed class DuplicateFinder
{
    // What version 1.0.0 first wrote for songs without an artist.
    private const string EarlierUnknownArtist = "ไม่ทราบศิลปิน";

    private readonly Dictionary<(string, string), List<double>> _known = [];

    public DuplicateFinder(IEnumerable<PhoneSong> songs)
    {
        foreach (PhoneSong song in songs) Add(song.Title, song.Artist, song.Milliseconds);
    }

    public bool Contains(string title, string artist, TimeSpan duration) =>
        _known.TryGetValue(Key(title, artist), out List<double>? lengths)
        && lengths.Any(ms => Math.Abs(ms - duration.TotalMilliseconds) <= 2000);

    public void Add(string title, string artist, TimeSpan duration) => Add(title, artist, duration.TotalMilliseconds);

    private void Add(string title, string artist, double milliseconds)
    {
        if (!_known.TryGetValue(Key(title, artist), out List<double>? lengths)) _known[Key(title, artist)] = lengths = [];
        lengths.Add(milliseconds);
    }

    // Songs without tags often carry the artist in the title, so "Artist - Title" is the same song as Title by Artist.
    private static (string, string) Key(string title, string artist)
    {
        (title, artist) = (Plain(title), Plain(artist));
        if (artist == Plain(TagService.UnknownArtist) || artist == EarlierUnknownArtist) artist = "";
        int dash = title.IndexOf(" - ", StringComparison.Ordinal);
        if (dash > 0 && title[(dash + 3)..].Trim() is { Length: > 0 } rest
            && title[..dash].Trim() is var lead && (artist == "" || artist == lead))
            return (rest, lead);
        return (title, artist);
    }

    private static string Plain(string text) => text.Trim().Normalize().ToUpperInvariant();
}
