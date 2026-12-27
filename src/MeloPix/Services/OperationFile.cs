using System.Security.Cryptography;
using Claunia.PropertyList;

namespace MeloPix.Services;

/// <summary>A song ready to send: the file on the PC and the names the phone will show.</summary>
public sealed record OutgoingSong(string Path, string Title, string Artist, string Album, Mp3Audio Audio)
{
    public string? AlbumArtist { get; init; }
    public string? Genre { get; init; }
    public int Year { get; init; }
    public int Track { get; init; }
    public int Disc { get; init; }

    public string GroupArtist => string.IsNullOrEmpty(AlbumArtist) ? Artist : AlbumArtist;
}

/// <summary>
/// The list of changes the phone imports. It only ever contains "keep the library as it is", "add this song",
/// "rename this song" and "remove this song".
/// Field layout follows rustunes, crates/music-protocol/src/protocol/mpeg.rs (MIT, Copyright (c) 2026 Feim Biba).
/// </summary>
public static class OperationFile
{
    public const int MaxSongs = 499;

    /// <summary>Returns the file's bytes and the new ID given to each song, in the same order.</summary>
    public static (byte[] Bytes, IReadOnlyList<long> SongIds) AddSongs(PhoneLibrary library, IReadOnlyList<OutgoingSong> songs)
    {
        if (songs.Count is 0 or > MaxSongs) throw new ArgumentException($"Send 1 to {MaxSongs} songs at a time");
        var used = new HashSet<long>(library.UsedIds);
        var albums = new Dictionary<(string, string), long>(library.Albums);
        var artists = new Dictionary<string, long>(library.Artists);
        var ids = new List<long>();

        var operations = new List<NSObject>();
        foreach (OutgoingSong song in songs)
        {
            long id = NewId(used);
            ids.Add(id);
            if (!artists.TryGetValue(song.GroupArtist, out long artistId))
                artists[song.GroupArtist] = artistId = NewId(used);
            if (!albums.TryGetValue((song.GroupArtist, song.Album), out long albumId))
                albums[(song.GroupArtist, song.Album)] = albumId = NewId(used);
            operations.Add(AddSong(song, id, albumId, artistId));
        }

        return (Write(library, operations), ids);
    }

    /// <summary>
    /// Changes the names of one song on the phone. Rules from rustunes, docs/05-receiver-operations.md section 2:
    /// a song that shares its artist with others may only move away if the phone uses it to represent that artist,
    /// otherwise the phone renames the artist for all of them.
    /// </summary>
    public static byte[] EditSong(PhoneLibrary library, long id, SongEdit edit)
    {
        PhoneSong song = Find(library, id);
        var item = new NSDictionary();
        void Text(string value, params string[] keys)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Any(char.IsControl) || value.Length > 1000)
                throw new ArgumentException($"'{value}' cannot be used as {keys[0]}");
            foreach (string key in keys) item.Add(key, new NSString(value));
        }

        if (edit.Title is { } title) Text(title, "title", "sort_name");
        if (edit.Genre is { } genre)
        {
            RefuseOtherSpelling(genre, library.Songs.Select(s => s.Genre));
            Text(genre, "genre");
        }
        if (edit.Year is { } year) item.Add("year", new NSNumber((long)year));
        if (edit.Track is { } track) item.Add("track_number", new NSNumber((long)track));
        if (edit.Group is { } group)
        {
            var used = new HashSet<long>(library.UsedIds);
            // Moving to another album within the same artist is safe for any song, as long as only the album is sent.
            if ((group.Artist, group.AlbumArtist) != (song.Artist, song.AlbumArtist))
            {
                if (!song.CanChangeGroup)
                    throw new PhoneException(PhoneProblem.SharedArtist, $"Other songs share the artist of '{song.Title}' and would be renamed with it");
                RefuseOtherSpelling(group.Artist, library.Songs.Select(s => s.Artist));
                RefuseOtherSpelling(group.AlbumArtist, library.Artists.Keys);
                Text(group.Artist, "artist", "sort_artist");
                Text(group.AlbumArtist, "album_artist", "sort_album_artist");
                item.Add("artist_pid", new NSNumber(library.Artists.TryGetValue(group.AlbumArtist, out long artistId) ? artistId : NewId(used)));
            }
            RefuseOtherSpelling(group.Album, library.Albums.Keys.Where(a => a.Artist == group.AlbumArtist).Select(a => a.Album));
            Text(group.Album, "album", "sort_album");
            item.Add("album_pid", new NSNumber(library.Albums.TryGetValue((group.AlbumArtist, group.Album), out long albumId) ? albumId : NewId(used)));
        }
        if (item.Count == 0) throw new ArgumentException("Nothing to change");
        return Write(library, [Dict(("operation", "update_track"), ("pid", id), ("item", item))]);
    }

    /// <summary>
    /// Removes songs from the phone's library and playlists; the phone then deletes their audio files itself
    /// (rustunes, docs/05-receiver-operations.md section 3).
    /// </summary>
    public static byte[] DeleteSongs(PhoneLibrary library, IReadOnlyCollection<long> ids)
    {
        if (ids.Count is 0 or > MaxSongs || ids.Distinct().Count() != ids.Count) throw new ArgumentException($"Delete 1 to {MaxSongs} different songs at a time");
        return Write(library, ids.Select(id => Dict(("operation", "delete_track"), ("pid", Find(library, id).Id))).ToList());
    }

    private static PhoneSong Find(PhoneLibrary library, long id)
    {
        PhoneSong song = library.Songs.SingleOrDefault(s => s.Id == id) ?? throw new PhoneException("The song is not on the iPhone");
        return song.IsSynced ? song : throw new PhoneException(PhoneProblem.NotSynced, $"'{song.Title}' did not come from a computer");
    }

    private static void RefuseOtherSpelling(string name, IEnumerable<string> known)
    {
        if (PhoneNames.OtherSpelling(name, known) is { } other)
            throw new PhoneException(PhoneProblem.OtherSpelling, $"The iPhone already spells '{name}' as '{other}'") { Detail = other };
    }

    internal static byte[] Write(PhoneLibrary library, IEnumerable<NSObject> changes)
    {
        NSObject keep = Dict(("operation", "update_db_info"), ("pid", library.DatabaseId),
            ("db_info", Dict(("primary_container_pid", library.PrimaryContainerId))));
        return BinaryPropertyListWriter.WriteToArray(Dict(("revision", (long)library.Anchor + 1), ("timestamp", DateTime.UtcNow),
            ("operations", new NSArray(changes.Prepend(keep).ToArray()))));
    }

    private static NSDictionary AddSong(OutgoingSong song, long id, long albumId, long artistId)
    {
        NSDictionary item = Dict(
            ("album_pid", albumId), ("artist_pid", artistId),
            ("title", song.Title), ("sort_name", song.Title),
            ("artist", song.Artist), ("sort_artist", song.Artist),
            ("album", song.Album), ("sort_album", song.Album),
            ("is_song", true), ("remember_bookmark", false), ("artwork_checksum", 0L),
            ("total_time_ms", song.Audio.Milliseconds));
        if (!string.IsNullOrEmpty(song.AlbumArtist))
        {
            item.Add("album_artist", new NSString(song.AlbumArtist));
            item.Add("sort_album_artist", new NSString(song.AlbumArtist));
        }
        if (!string.IsNullOrEmpty(song.Genre)) item.Add("genre", new NSString(song.Genre));
        if (song.Year > 0) item.Add("year", new NSNumber((long)song.Year));
        if (song.Track > 0) item.Add("track_number", new NSNumber((long)song.Track));
        if (song.Disc > 0) item.Add("disc_number", new NSNumber((long)song.Disc));

        return Dict(
            ("operation", "insert_track"), ("pid", id), ("item", item),
            ("avformat_info", Dict(
                ("audio_format", (long)song.Audio.FormatCode), ("bit_rate", (long)song.Audio.BitRateKbps),
                ("sample_rate", (double)song.Audio.SampleRate), ("channels", (long)song.Audio.Channels),
                ("duration", song.Audio.Samples))),
            ("location", Dict(("kind", "MPEG audio file"))),
            ("item_stats", Dict(
                ("play_count_recent", 0L), ("play_count_user", 0L), ("skip_count_recent", 0L), ("skip_count_user", 0L),
                ("has_been_played", false))));
    }

    internal static long NewId(HashSet<long> used)
    {
        while (true)
        {
            long id = BitConverter.ToInt64(RandomNumberGenerator.GetBytes(8));
            if (id is < 0 or > 1000 && used.Add(id)) return id;
        }
    }

    internal static NSDictionary Dict(params (string Key, object Value)[] entries)
    {
        var result = new NSDictionary();
        foreach ((string key, object value) in entries)
            result.Add(key, value switch
            {
                NSObject ready => ready,
                string text => new NSString(text),
                bool flag => new NSNumber(flag),
                long number => new NSNumber(number),
                double real => new NSNumber(real),
                byte[] data => new NSData(data),
                DateTime time => new NSDate(time),
                _ => throw new ArgumentException($"No property list form for {value.GetType()}"),
            });
        return result;
    }
}
