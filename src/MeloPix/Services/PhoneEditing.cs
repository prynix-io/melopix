namespace MeloPix.Services;

/// <summary>A change to one song, with the song as the user saw it.</summary>
public sealed record PhoneEdit(PhoneSong Song, SongEdit Change);

/// <summary>Edits are saved in order. The first <paramref name="Saved"/> were read back from the phone; the rest are untouched.</summary>
public sealed record EditOutcome(int Saved, Exception? Error);

/// <summary>The songs that are gone from the phone, as read back from it, and what stopped the rest.</summary>
public sealed record DeleteOutcome(IReadOnlyList<PhoneSong> Deleted, Exception? Error);

/// <summary>Compares the phone before and after a change.</summary>
public static class EditCheck
{
    public static bool HasSameNames(this PhoneSong a, PhoneSong b) =>
        (a.Title, a.Artist, a.Album, a.AlbumArtist, a.Track, a.Genre, a.Year, a.File) == (b.Title, b.Artist, b.Album, b.AlbumArtist, b.Track, b.Genre, b.Year, b.File);

    public static bool IsApplied(PhoneSong now, SongEdit change) =>
        (change.Title is null || now.Title == change.Title)
        && (change.Genre is null || now.Genre == change.Genre)
        && (change.Year is null || now.Year == change.Year) && (change.Track is null || now.Track == change.Track)
        && (change.Group is not { } group || (now.Artist, now.Album, now.AlbumArtist) == (group.Artist, group.Album, group.AlbumArtist));

    /// <summary>Names of songs, artists and albums that changed although only one song was edited.</summary>
    public static IReadOnlyList<string> Unexpected(PhoneLibrary before, PhoneLibrary after, long edited) =>
        Compare(before, after, (was, now) => now is not null && (was.Id == edited || now.HasSameNames(was)));

    /// <summary>The same for a deletion: only the chosen songs may be missing.</summary>
    public static IReadOnlyList<string> Unexpected(PhoneLibrary before, PhoneLibrary after, IReadOnlySet<long> deleted) =>
        Compare(before, after, (was, now) => now is null ? deleted.Contains(was.Id) : now.HasSameNames(was));

    private static IReadOnlyList<string> Compare(PhoneLibrary before, PhoneLibrary after, Func<PhoneSong, PhoneSong?, bool> isFine)
    {
        Dictionary<long, PhoneSong> now = after.Songs.ToDictionary(s => s.Id);
        // The phone looks after songs of the Apple Account by itself, and those may change at any time.
        return before.Songs.Where(s => s.IsSynced ? !isFine(s, now.GetValueOrDefault(s.Id)) : s.IsOnPhone && !now.ContainsKey(s.Id)).Select(s => s.Title)
            .Concat(before.Artists.Where(a => after.Artists.TryGetValue(a.Key, out long id) && id != a.Value).Select(a => a.Key))
            .Concat(before.Albums.Where(a => after.Albums.TryGetValue(a.Key, out long id) && id != a.Value).Select(a => a.Key.Album))
            .ToList();
    }
}
