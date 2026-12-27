using System.Text.RegularExpressions;

namespace MeloPix.Services;

/// <summary>An artist read from a title. When not sure, the user has to look at it before it is saved.</summary>
public sealed record ArtistGuess(string Artist, bool IsSure);

/// <summary>Reads the artist from titles such as "BLACKPINK - Shut Down MV".</summary>
public sealed partial class ArtistGuesser
{
    private readonly List<string> _known;

    /// <summary>Learns names from songs that have an artist and from the clear titles, to help with the unclear ones.</summary>
    public ArtistGuesser(IReadOnlyList<PhoneSong> songs)
    {
        _known = songs.Select(s => s.Artist.Trim()).Where(a => a != "")
            .Concat(songs.Select(s => Split(s.Title)).OfType<ArtistGuess>().Where(g => g.IsSure).Select(g => g.Artist))
            .Distinct().ToList();
    }

    public ArtistGuess? Guess(string title)
    {
        if (Split(title) is { } found) return found with { Artist = Known(found.Artist) ?? found.Artist };
        // "NewJeans Attention" has no dash, but NewJeans is the artist of other songs.
        string? start = _known.Where(k => title.StartsWith(k + " ", StringComparison.OrdinalIgnoreCase)).MaxBy(k => k.Length);
        return start is null ? null : new ArtistGuess(start, false);
    }

    // The phone's own spelling comes first in the list and wins.
    private string? Known(string artist) => _known.FirstOrDefault(k => PhoneNames.SameGroup.Equals(k, artist));

    private static ArtistGuess? Split(string title)
    {
        if (Parts().Match(LeadingNumber().Replace(title.Trim(), "")) is not { Success: true } match) return null;
        string artist = match.Groups[1].Value.Trim();
        // "Loco  Punch" lost a character such as "&", and "City Hunter OST" is a series, not an artist.
        bool sure = !artist.Contains("  ") && !Soundtrack().IsMatch(artist);
        return new ArtistGuess(Spaces().Replace(artist, " "), sure);
    }

    // The dash needs a space after it, so "T-Pop" and "Jay-Z" stay whole.
    [GeneratedRegex(@"^(.*?\S)\s*[-–—]\s+\S")] private static partial Regex Parts();
    [GeneratedRegex(@"^\d{1,3}\s*[.\-)]\s+")] private static partial Regex LeadingNumber();
    [GeneratedRegex(@"\b(OST|soundtrack)\b|เพลงประกอบ", RegexOptions.IgnoreCase)] private static partial Regex Soundtrack();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
}
