using System.IO;
using Microsoft.Data.Sqlite;

namespace MeloPix.Services;

public sealed record PhoneSong(long Id, string Title, string Artist, string Album, double Milliseconds, string File)
{
    public string AlbumArtist { get; init; } = "";
    public int Track { get; init; }
    public string Genre { get; init; } = "";
    public int Year { get; init; }
    /// <summary>False when moving the song to another artist would rename the artist for other songs too.</summary>
    public bool CanChangeGroup { get; init; }
    /// <summary>False for songs the phone got by itself, such as purchases. A computer has no ID to name them by.</summary>
    public bool IsSynced { get; init; } = true;
    /// <summary>False for purchases the phone only lists: the Apple Account has them, but their audio is not on the phone.</summary>
    public bool IsOnPhone => IsSynced || File != "";
}

/// <summary>A read-only snapshot of the phone's Music database, plus the identity a sync session must repeat.</summary>
public sealed class PhoneLibrary
{
    private const string ITunesFolder = "/iTunes_Control/iTunes/";

    public required uint Anchor { get; init; }
    public required long DatabaseId { get; init; }
    public required long PrimaryContainerId { get; init; }
    public required string LibraryId { get; init; }
    public required IReadOnlyList<PhoneSong> Songs { get; init; }
    public required IReadOnlySet<long> UsedIds { get; init; }
    /// <summary>Albums the phone already has, keyed by album artist and album name.</summary>
    public required IReadOnlyDictionary<(string Artist, string Album), long> Albums { get; init; }
    public required IReadOnlyDictionary<string, long> Artists { get; init; }

    public static PhoneLibrary Read(PhoneFiles phone)
    {
        // A phone no computer has synced has no identity yet. MusicSender.Prepare gives it one.
        if (!phone.Exists(ITunesFolder + "iTunesPrefs") || !phone.Exists(ITunesFolder + "MediaLibrary.sqlitedb"))
            throw NotSynced(phone);
        try
        {
            string libraryId = ReadLibraryId(phone.ReadAll(ITunesFolder + "iTunesPrefs"));
            return WithCopy(phone, path => Parse(path, libraryId));
        }
        catch (PhoneException ex) when (ex.Problem == PhoneProblem.NeverSynced) { throw NotSynced(phone); }
    }

    // "Never synced" offers to prepare the phone, so it must be true.
    private static PhoneException NotSynced(PhoneFiles phone) =>
        NewDevice.Obstacle(phone) ?? new PhoneException(PhoneProblem.NeverSynced, "No computer has synced music to this iPhone yet");

    /// <summary>Null when no computer has ever synced this phone, otherwise what shows that one has.</summary>
    public static string? SignOfSync(PhoneFiles phone)
    {
        if (!phone.Exists(ITunesFolder + "MediaLibrary.sqlitedb")) return "no music database";
        if (phone.Exists(ITunesFolder + "iTunesCDB")) return "iTunesCDB";
        return WithCopy(phone, SignOfSync);
    }

    internal static string? SignOfSync(string path)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        db.Open();
        if ((string)Rows(db, "PRAGMA integrity_check").First()[0] != "ok") return "damaged music database";
        if (Rows(db, "SELECT 1 FROM db_info").Count > 0) return "db_info";
        if (Rows(db, "SELECT 1 FROM _MLDatabaseProperties WHERE key = 'MLSyncClientSyncAnchor'").Count > 0) return "sync anchor";
        return new[] { "item_store", "album", "album_artist", "container" }
            .FirstOrDefault(table => Rows(db, $"SELECT 1 FROM {table} WHERE sync_id != 0 LIMIT 1").Count > 0);
    }

    private static T WithCopy<T>(PhoneFiles phone, Func<string, T> read)
    {
        string folder = Directory.CreateTempSubdirectory("MeloPix").FullName;
        try
        {
            foreach (string name in new[] { "MediaLibrary.sqlitedb", "MediaLibrary.sqlitedb-wal", "MediaLibrary.sqlitedb-shm" })
            {
                if (!phone.Exists(ITunesFolder + name)) continue;
                using FileStream copy = File.Create(Path.Combine(folder, name));
                phone.Read(ITunesFolder + name, copy);
            }
            return read(Path.Combine(folder, "MediaLibrary.sqlitedb"));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    /// <summary>The library this phone belongs to, as the computer that first synced it recorded it.</summary>
    internal static string ReadLibraryId(byte[] prefs)
    {
        if (prefs.Length != 1232 || !prefs.AsSpan(0, 4).SequenceEqual("frpd"u8) || prefs[8] != 1)
            throw new PhoneException(PhoneProblem.NeverSynced, "The iPhone's library identity is missing or in an unknown format");
        ulong catalog = BitConverter.ToUInt64(prefs, 12), user = BitConverter.ToUInt64(prefs, 20);
        if (catalog == 0 || user == 0 || catalog == user) throw new PhoneException(PhoneProblem.NeverSynced, "The iPhone's library identity is empty");
        return (catalog ^ user).ToString("X16");
    }

    internal static PhoneLibrary Parse(string path, string libraryId)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        db.Open();
        if ((string)Rows(db, "PRAGMA integrity_check").First()[0] != "ok") throw new PhoneException("The copied music database is damaged");

        if (Rows(db, "SELECT db_pid, primary_container_pid FROM db_info") is not [{ } info]
            || Rows(db, "SELECT value FROM _MLDatabaseProperties WHERE key = 'MLSyncClientSyncAnchor'") is not [{ } anchor])
            throw new PhoneException(PhoneProblem.NeverSynced, "The music database has no sync identity");
        List<PhoneSong> songs = Rows(db, """
            SELECT s.sync_id, e.title, coalesce(ia.item_artist, ''), coalesce(al.album, ''), e.total_time_ms,
                   CASE WHEN i.base_location_id = 0 OR e.location = '' THEN '' ELSE b.path || '/' || e.location END,
                   coalesce(aa.album_artist, ''), i.track_number,
                   (ia.item_artist_pid IS NULL OR ia.representative_item_pid = i.item_pid)
                   AND (aa.album_artist_pid IS NULL OR aa.representative_item_pid = i.item_pid),
                   coalesce(g.genre, ''), coalesce(e.year, 0), i.item_pid, i.in_my_library
            FROM item i JOIN item_extra e USING (item_pid) JOIN item_store s USING (item_pid)
            LEFT JOIN item_artist ia USING (item_artist_pid) LEFT JOIN album al USING (album_pid)
            LEFT JOIN album_artist aa ON aa.album_artist_pid = i.album_artist_pid
            LEFT JOIN genre g ON g.genre_id = i.genre_id
            LEFT JOIN base_location b ON b.base_location_id = i.base_location_id
            """)
            // The phone also remembers songs it only streamed or suggested. The Music app doesn't list those.
            .Where(r => (long)r[0] != 0 || Convert.ToInt64(r[12]) != 0 || r[5] as string is { Length: > 0 })
            .Select(r => new PhoneSong((long)r[0] != 0 ? (long)r[0] : (long)r[11], r[1] as string ?? "", (string)r[2], (string)r[3], Convert.ToDouble(r[4]), r[5] as string ?? "")
                { AlbumArtist = (string)r[6], Track = Convert.ToInt32(r[7] is DBNull ? 0 : r[7]), CanChangeGroup = Convert.ToInt64(r[8]) != 0,
                  Genre = (string)r[9], Year = Convert.ToInt32(r[10]), IsSynced = (long)r[0] != 0 })
            .ToList();

        var used = new HashSet<long> { (long)info[0], (long)info[1] };
        foreach (string table in new[] { "item_store", "album", "album_artist", "container" })
            used.UnionWith(Rows(db, $"SELECT sync_id FROM {table}").Select(r => (long)r[0]));

        var artists = new Dictionary<string, long>();
        foreach (object[] r in Rows(db, "SELECT album_artist, sync_id FROM album_artist WHERE sync_id != 0"))
            artists.TryAdd(r[0] as string ?? "", (long)r[1]);
        var albums = new Dictionary<(string, string), long>();
        foreach (object[] r in Rows(db, """
            SELECT coalesce(aa.album_artist, ''), al.album, al.sync_id
            FROM album al LEFT JOIN album_artist aa USING (album_artist_pid) WHERE al.sync_id != 0
            """))
            albums.TryAdd(((string)r[0], r[1] as string ?? ""), (long)r[2]);

        return new PhoneLibrary
        {
            Anchor = uint.Parse(Convert.ToString(anchor[0])!),
            DatabaseId = (long)info[0],
            PrimaryContainerId = (long)info[1],
            LibraryId = libraryId,
            Songs = songs,
            UsedIds = used,
            Albums = albums,
            Artists = artists,
        };
    }

    private static List<object[]> Rows(SqliteConnection db, string sql)
    {
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = sql;
        using SqliteDataReader reader = command.ExecuteReader();
        var rows = new List<object[]>();
        while (reader.Read())
        {
            var row = new object[reader.FieldCount];
            reader.GetValues(row);
            rows.Add(row);
        }
        return rows;
    }
}
