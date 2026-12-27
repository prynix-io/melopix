using System.IO;
using System.Text.RegularExpressions;

namespace MeloPix.Services;

/// <summary>The names and numbers shown in the Music app for one MP3 on the PC.</summary>
public sealed record SongInfo(string Path)
{
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string Album { get; init; } = "";
    public string AlbumArtist { get; init; } = "";
    public string Genre { get; init; } = "";
    public int Year { get; init; }
    public int Track { get; init; }
    public int Disc { get; init; }
    public TimeSpan Duration { get; init; }

    /// <summary>True when the file does not say in which alphabet some of its names are, so another one can be tried.</summary>
    public bool HasOldText { get; init; }
    /// <summary>True when the file held only question marks for a name and the file name was used instead.</summary>
    public bool HadLostText { get; init; }

    /// <summary>The artist an album is filed under. Music shows one album per album artist and album name.</summary>
    public string GroupArtist => AlbumArtist.Trim() is { Length: > 0 } name ? name : Artist.Trim();
}

public static partial class TagService
{
    public const string UnknownArtist = "Unknown Artist";
    public const string UnknownAlbum = "Unknown Album";

    /// <summary>Reads a song. Throws InvalidDataException when the file is not a playable MP3.</summary>
    public static SongInfo Read(string path) => Read(path, TextLanguage.AsStored);

    /// <summary>Reads a song whose old names are in the given language. Unicode names are not affected.</summary>
    public static SongInfo Read(string path, TextLanguage language)
    {
        Mp3Audio audio = Mp3Audio.Read(path);
        TagLib.Tag? tag = null;
        string separator = ", ";
        try
        {
            using var file = TagLib.File.Create(path, "audio/mpeg", TagLib.ReadStyle.None);
            tag = file.Tag;
            // ID3v2.3 separates artists with "/", so the library also cuts AC/DC in two. Put it back as written.
            if (file.GetTag(TagLib.TagTypes.Id3v2) is TagLib.Id3v2.Tag { Version: < 4 }) separator = "/";
        }
        catch (Exception ex) when (ex is TagLib.CorruptFileException or TagLib.UnsupportedFormatException)
        {
            // Damaged tags do not make the audio unusable; the file name is used instead.
        }

        (string? fileArtist, string fileTitle, int fileTrack) = ParseFileName(System.IO.Path.GetFileNameWithoutExtension(path));
        bool isOld = false;
        string Name(string? stored)
        {
            if (string.IsNullOrEmpty(stored)) return "";
            if (ThaiText.FromUtf8(stored) is { } utf8) return Clean(utf8);
            if (!stored.Any(c => c >= 0x80) || ThaiText.ToBytes(stored) is not { } bytes) return Clean(stored);
            isOld = true;
            // Old tags end after 30 bytes, sometimes in the middle of a letter.
            return Clean(language == TextLanguage.AsStored ? ThaiText.WesternSigns(stored) : language.Read(bytes).TrimEnd('\uFFFD'));
        }

        string title = Name(tag?.Title), artist = Name(string.Join(separator, tag?.Performers ?? [])), album = Name(tag?.Album),
            albumArtist = Name(string.Join(separator, tag?.AlbumArtists ?? [])), genre = Name(tag?.FirstGenre);
        bool artistLost = IsLost(artist), lost = artistLost || IsLost(title) || IsLost(album) || IsLost(albumArtist) || IsLost(genre);
        if (lost) (title, artist, album, albumArtist, genre) = (Kept(title), Kept(artist), Kept(album), Kept(albumArtist), Kept(genre));
        return new SongInfo(path)
        {
            Title = title != "" ? title : fileTitle,
            Artist = First(artist, title == "" || artistLost ? fileArtist : null, UnknownArtist),
            Album = First(album, UnknownAlbum),
            AlbumArtist = albumArtist,
            Genre = genre,
            HasOldText = isOld,
            HadLostText = lost,
            Year = tag?.Year is > 0 and < 10000 and uint year ? (int)year : 0,
            Track = tag?.Track is > 0 and < 10000 and uint track ? (int)track : title == "" ? fileTrack : 0,
            Disc = tag?.Disc is > 0 and < 1000 and uint disc ? (int)disc : 0,
            Duration = TimeSpan.FromMilliseconds(audio.Milliseconds),
        };
    }

    /// <summary>
    /// True when a program could not store any letter of the name and wrote question marks. The letters are gone for
    /// good. A file name cannot contain question marks, so it still has the real name.
    /// </summary>
    internal static bool IsLost(string name) => name.Count(c => c == '?') >= 3 && !name.Any(char.IsLetterOrDigit);

    // In a file with lost names, question marks in the other names are lost letters too.
    private static string Kept(string name) => LostLetters().Replace(name, " ").Trim();

    [GeneratedRegex(@"\s*\?{2,}\s*")]
    private static partial Regex LostLetters();

    /// <summary>Copies the MP3 and writes the edited tags into the copy. The original file is only read.</summary>
    public static OutgoingSong PrepareCopy(SongInfo song, string folder)
    {
        string copy = System.IO.Path.Combine(folder, Guid.NewGuid().ToString("N") + ".mp3");
        File.Copy(song.Path, copy);
        File.SetAttributes(copy, FileAttributes.Normal);

        SongInfo info = song with
        {
            Title = Clean(song.Title), Artist = First(Clean(song.Artist), UnknownArtist), Album = First(Clean(song.Album), UnknownAlbum),
            AlbumArtist = Clean(song.AlbumArtist), Genre = Clean(song.Genre),
        };
        try
        {
            using var file = TagLib.File.Create(copy, "audio/mpeg", TagLib.ReadStyle.None);
            // ID3v1 cannot hold Thai text.
            file.RemoveTags(TagLib.TagTypes.Id3v1);
            var tag = (TagLib.Id3v2.Tag)file.GetTag(TagLib.TagTypes.Id3v2, true);
            tag.Version = 4;
            tag.Title = info.Title;
            tag.Performers = [info.Artist];
            tag.Album = info.Album;
            tag.AlbumArtists = info.AlbumArtist == "" ? [] : [info.AlbumArtist];
            tag.Genres = info.Genre == "" ? [] : [info.Genre];
            tag.Year = (uint)info.Year;
            tag.Track = (uint)info.Track;
            tag.Disc = (uint)info.Disc;
            file.Save();
        }
        catch (Exception ex) when (ex is TagLib.CorruptFileException or TagLib.UnsupportedFormatException)
        {
            // The phone takes the names from the sync data, not from the file, so an untagged copy still works.
            File.Copy(song.Path, copy, overwrite: true);
        }

        return new OutgoingSong(copy, info.Title, info.Artist, info.Album, Mp3Audio.Read(copy))
        {
            AlbumArtist = info.AlbumArtist, Genre = info.Genre, Year = info.Year, Track = info.Track, Disc = info.Disc,
        };
    }

    /// <summary>Understands "Artist - Title", "03 Title", "03. Artist - Title" and "03 - Title".</summary>
    internal static (string? Artist, string Title, int Track) ParseFileName(string name)
    {
        string text = Clean(name.Replace('_', ' '));
        int track = 0;
        if (LeadingNumber().Match(text) is { Success: true } number)
        {
            track = int.Parse(number.Groups[1].Value);
            text = text[number.Length..];
        }
        int dash = text.IndexOf(" - ", StringComparison.Ordinal);
        if (dash > 0 && text[(dash + 3)..].Trim() is { Length: > 0 } title) return (text[..dash].Trim(), title, track);
        return (null, text, track);
    }

    // Two digits, or one followed by punctuation, so "7 Years" and "1999" stay titles.
    [GeneratedRegex(@"^(\d{2}(?=\s|[.\-)])|\d(?=[.)]))\s*[.\-)]?\s+(?=\S)")]
    private static partial Regex LeadingNumber();

    private static string First(params string?[] values) => values.First(v => !string.IsNullOrEmpty(v))!;

    // The phone refuses control characters, and names over 4 KB.
    private static string Clean(string? text)
    {
        if (text is null) return "";
        string clean = new string(text.Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
        return clean.Length <= 1000 ? clean : clean[..1000];
    }
}
