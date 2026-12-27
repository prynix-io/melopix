namespace MeloPix.Services;

/// <summary>
/// New names for a song that is already on the phone. Null means "leave as it is". Artist, album and album artist
/// belong together: the phone files a song by all three, and sending only some of them leaves its lists inconsistent.
/// </summary>
public sealed record SongEdit
{
    public string? Title { get; init; }
    public SongGroup? Group { get; init; }
    public string? Genre { get; init; }
    public int? Year { get; init; }
    public int? Track { get; init; }
}

public sealed record SongGroup(string Artist, string Album, string AlbumArtist);
