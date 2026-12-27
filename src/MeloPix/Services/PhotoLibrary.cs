using System.IO;
using Microsoft.Data.Sqlite;

namespace MeloPix.Services;

/// <summary>A photo or video in the phone's Photos app. <paramref name="Name"/> is the file name Photos shows, which can differ from the name on the phone's disk.</summary>
public sealed record PhonePhoto(string Id, string Name, string PhonePath, DateTimeOffset Taken, long Size)
{
    public bool IsVideo { get; init; }
    /// <summary>A photo with a short video beside it.</summary>
    public bool IsLive { get; init; }
    /// <summary>The phone keeps changes to this photo apart from the original. Not every one has a finished edited copy.</summary>
    public bool MayBeEdited { get; init; }
    /// <summary>Put on the phone by iTunes or Finder, shown under "From My Mac".</summary>
    public bool IsSynced { get; init; }
    /// <summary>The synced album, or empty.</summary>
    public string Album { get; init; } = "";
    /// <summary>When it came to the phone, which is later than when it was taken for photos from elsewhere.</summary>
    public DateTimeOffset Added { get; init; }
    /// <summary>The file on this PC that it was sent from, when this program sent it.</summary>
    public PcFile? SentFrom { get; init; }
}

/// <summary>Size and time of a file on this PC. They stay the same when it is moved or renamed.</summary>
public sealed record PcFile(long Size, DateTimeOffset Time);

/// <summary>Reads the list of photos from a copy of the phone's Photos database. The phone's own database is never written to.</summary>
public static class PhotoLibrary
{
    private const string Database = "/PhotoData/Photos.sqlite";
    private const int SyncedPhoto = 256, SyncedAlbum = 1550;

    public static IReadOnlyList<PhonePhoto> Read(PhoneFiles phone, CancellationToken stop = default, Action<double>? progress = null)
    {
        if (!phone.Exists(Database)) throw new PhoneException(PhoneProblem.NoPhotoLibrary, "No photo database");
        string folder = Directory.CreateTempSubdirectory("MeloPix").FullName;
        try
        {
            string path = Path.Combine(folder, "Photos.sqlite");
            // The phone may tidy its database while it is copied. Then the two files do not belong together.
            for (int left = 3; ; left--)
            {
                string before = Stamp(phone);
                Copy(phone, Database, path, stop, progress);
                // Without the -shm file, SQLite works out by itself which part of the log is valid.
                if (phone.Exists(Database + "-wal")) Copy(phone, Database + "-wal", path + "-wal", stop);
                else File.Delete(path + "-wal");
                if (Stamp(phone) == before) break;
                if (left == 1) throw new PhoneException("The photo database keeps changing");
            }
            return Parse(path);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    private static string Stamp(PhoneFiles phone)
    {
        IReadOnlyDictionary<string, string> info = phone.Info(Database) ?? throw new PhoneException("The photo database is gone");
        return info.GetValueOrDefault("st_size") + "/" + info.GetValueOrDefault("st_mtime");
    }

    private static void Copy(PhoneFiles phone, string from, string to, CancellationToken stop, Action<double>? progress = null)
    {
        using FileStream copy = File.Create(to);
        double size = Math.Max(1, phone.Size(from));
        phone.Read(from, copy, stop, progress is null ? null : read => progress(Math.Min(1, read / size)));
    }

    internal static IReadOnlyList<PhonePhoto> Parse(string path)
    {
        try
        {
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
            db.Open();
            Dictionary<long, string> albums = Albums(db);
            var photos = new List<PhonePhoto>();
            using SqliteCommand command = db.CreateCommand();
            // Leaves out Recently Deleted, Hidden, and the shots of a burst that Photos does not show.
            command.CommandText = """
                SELECT a.Z_PK, a.ZUUID, coalesce(x.ZORIGINALFILENAME, a.ZFILENAME), a.ZDIRECTORY, a.ZFILENAME, a.ZDATECREATED,
                       coalesce(x.ZTIMEZONEOFFSET, 0), coalesce(x.ZORIGINALFILESIZE, 0), a.ZKIND, a.ZKINDSUBTYPE, a.ZADJUSTMENTSSTATE, a.ZSAVEDASSETTYPE, a.ZADDEDDATE
                FROM ZASSET a LEFT JOIN ZADDITIONALASSETATTRIBUTES x ON x.ZASSET = a.Z_PK
                WHERE a.ZTRASHEDSTATE = 0 AND a.ZHIDDEN = 0 AND a.ZVISIBILITYSTATE = 0 AND a.ZDIRECTORY IS NOT NULL AND a.ZFILENAME IS NOT NULL
                ORDER BY a.ZDATECREATED, a.Z_PK
                """;
            using SqliteDataReader row = command.ExecuteReader();
            while (row.Read())
            {
                bool synced = row.GetInt64(11) == SyncedPhoto;
                photos.Add(new PhonePhoto(row.GetString(1), row.GetString(2), $"/{row.GetString(3)}/{row.GetString(4)}",
                    Time(row.IsDBNull(5) ? 0 : row.GetDouble(5), row.GetInt64(6)), row.GetInt64(7))
                {
                    IsVideo = row.GetInt64(8) == 1, IsLive = row.GetInt64(8) == 0 && row.GetInt64(9) == 2, MayBeEdited = row.GetInt64(10) != 0,
                    Added = Time(row.IsDBNull(12) ? 0 : row.GetDouble(12), 0), IsSynced = synced, Album = synced ? albums.GetValueOrDefault(row.GetInt64(0), "") : "",
                });
            }
            return photos;
        }
        catch (Exception ex) when (ex is SqliteException or InvalidOperationException or InvalidCastException)
        {
            throw new PhoneException(PhoneProblem.UnknownPhotoLibrary, "The photo database could not be read: " + ex.Message);
        }
    }

    // Apple counts seconds from 2001. Zones are kept as the phone recorded them, so a photo stays in the month it was taken in.
    private static DateTimeOffset Time(double seconds, long zone)
    {
        var utc = new DateTimeOffset(2001, 1, 1, 0, 0, 0, TimeSpan.Zero);
        return utc.AddSeconds(Math.Clamp(seconds, -6e10, 2e11)).ToOffset(TimeSpan.FromMinutes(Math.Clamp(zone / 60, -840, 840)));
    }

    /// <summary>The first synced album of each photo. The numbers in the linking table's name differ between iOS versions.</summary>
    private static Dictionary<long, string> Albums(SqliteConnection db)
    {
        long album = Number(db, "SELECT Z_ENT FROM Z_PRIMARYKEY WHERE Z_NAME = 'GenericAlbum'"), asset = Number(db, "SELECT Z_ENT FROM Z_PRIMARYKEY WHERE Z_NAME = 'Asset'");
        // The link belongs to the entity of ordinary albums, a kind of GenericAlbum that is numbered on its own.
        long link = Number(db, "SELECT Z_ENT FROM Z_PRIMARYKEY WHERE Z_NAME = 'Album'", album);
        var albums = new Dictionary<long, string>();
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = $"""
            SELECT j.Z_{asset}ASSETS, g.ZTITLE FROM Z_{link}ASSETS j JOIN ZGENERICALBUM g ON g.Z_PK = j.Z_{link}ALBUMS
            WHERE g.ZKIND = {SyncedAlbum} AND g.ZTRASHEDSTATE = 0 AND g.ZTITLE IS NOT NULL ORDER BY g.Z_PK
            """;
        using SqliteDataReader row = command.ExecuteReader();
        while (row.Read()) albums.TryAdd(row.GetInt64(0), row.GetString(1));
        return albums;
    }

    private static long Number(SqliteConnection db, string sql, long? otherwise = null)
    {
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar() as long? ?? otherwise ?? throw new InvalidOperationException("nothing found: " + sql);
    }
}
