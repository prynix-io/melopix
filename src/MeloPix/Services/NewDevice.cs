using System.IO;
using System.Security.Cryptography;
using System.Text;
using Claunia.PropertyList;
using static MeloPix.Services.OperationFile;

namespace MeloPix.Services;

/// <summary>
/// What an iPhone or iPad no computer has synced music to needs before it can take songs: a library identity, and
/// one first session that carries no songs. The recipe follows rustunes, docs/10-library-ownership-and-first-sync.md
/// and crates/music-protocol/src/catalogue/prefs.rs (MIT, Copyright (c) 2026 Feim Biba).
/// </summary>
public static class NewDevice
{
    internal const string ITunesFolder = "/iTunes_Control/iTunes/";
    internal const string Prefs = ITunesFolder + "iTunesPrefs";
    internal const string PrefsList = ITunesFolder + "iTunesPrefs.plist";
    // The first name of this program. It stays, because IsOurs knows the devices that were set up by it.
    internal const string Owner = "iPhone Transfer";

    /// <summary>The settings Apple Devices writes when it adopts a phone with music sync off.</summary>
    private static readonly (int At, byte Value)[] Settings =
    [
        (0x06, 25), (0x08, 1), (0x0b, 1), (0x23, 1), (0x30, 1), (0x35, 2), (0x4b, 1), (0x4c, 1), (0x59, 1), (0x5b, 4),
        (0x68, 2), (0x7a, 1), (0x99, 2), (0x9d, 1), (0x9e, 1), (0xa9, 1), (0xab, 1), (0xae, 1), (0xf4, 0xff), (0x10f, 1),
        (0x117, 0x0f), (0x11d, 1), (0x11f, 1), (0x124, 1), (0x125, 1), (0x126, 0x80),
    ];

    private static readonly string[] Lists =
    [
        "AudiobookPlaylistIDs", "AudiobookTrackIDs", "BookTrackIDs", "LibraryBookTrackIDs", "MoviePlaylistIDs", "MovieTrackIDs",
        "MusicAlbumIDs", "MusicArtistIDs", "MusicGenreIDs", "MusicPlaylistIDs", "MusicTrackIDs", "PodcastChannelIDs",
        "PodcastPlaylistIDs", "PodcastTrackIDs", "TVShowAlbumIDs", "TVShowPlaylistIDs", "TVShowSeriesIDs", "TVShowTrackIDs",
    ];

    /// <summary>
    /// The identity file. The phone never reads it, but iTunes does: with it, iTunes sees another computer's library
    /// instead of taking the phone over, and emptying it, as soon as it is connected.
    /// </summary>
    internal static byte[] CreatePrefs(ulong catalog, ulong user)
    {
        if (catalog == 0 || user == 0 || catalog == user) throw new ArgumentException("Both IDs must be set and differ");
        byte[] prefs = new byte[1232];
        "frpd"u8.CopyTo(prefs);
        prefs[4] = 1;
        foreach ((int at, byte value) in Settings) prefs[at] = value;
        BitConverter.TryWriteBytes(prefs.AsSpan(0x0c), catalog);
        BitConverter.TryWriteBytes(prefs.AsSpan(0x14), user);
        BitConverter.TryWriteBytes(prefs.AsSpan(0x60), catalog);
        // User name and computer name, once for music and once for podcasts.
        foreach (int at in new[] { 0x180, 0x1c0, 0x240, 0x280 }) Encoding.ASCII.GetBytes(Owner, prefs.AsSpan(at));
        return prefs;
    }

    internal static byte[] CreateNewPrefs()
    {
        ulong user = NewNumber(), catalog = NewNumber();
        return CreatePrefs(catalog, user);
    }

    private static ulong NewNumber() => BitConverter.ToUInt64(RandomNumberGenerator.GetBytes(8)) | 1UL << 40;

    /// <summary>True for an identity file this program wrote, so an interrupted preparation can be finished.</summary>
    internal static bool IsOurs(byte[] prefs) =>
        prefs.Length == 1232 && CreatePrefsLike(prefs) is { } same && same.AsSpan().SequenceEqual(prefs);

    private static byte[]? CreatePrefsLike(byte[] prefs)
    {
        ulong catalog = BitConverter.ToUInt64(prefs, 0x0c), user = BitConverter.ToUInt64(prefs, 0x14);
        return catalog == 0 || user == 0 || catalog == user ? null : CreatePrefs(catalog, user);
    }

    /// <summary>
    /// Why this phone may not be prepared, or null when it may. Only one without any sign of an earlier sync may be,
    /// so nobody's synced library is ever taken over.
    /// </summary>
    internal static PhoneException? Obstacle(PhoneFiles files)
    {
        if (!files.Exists(ITunesFolder + "MediaLibrary.sqlitedb"))
            return new PhoneException(PhoneProblem.NoMusicLibrary, "The iPhone has no music database yet");
        if (PhoneLibrary.SignOfSync(files) is { } sign)
            return new PhoneException(PhoneProblem.UnclearLibrary, "A computer synced this iPhone before, but its library identity is unusable: " + sign);
        // Our own identity file without the rest is a preparation that was cut off. It can be finished.
        bool isForeign = files.Exists(Prefs) ? !IsOurs(files.ReadAll(Prefs)) : files.Exists(PrefsList);
        return isForeign ? new PhoneException(PhoneProblem.UnclearLibrary, "Another program's settings are on the iPhone") : null;
    }

    internal static byte[] CreatePrefsList(byte[] prefs)
    {
        var entries = new SortedDictionary<string, NSObject>(StringComparer.Ordinal)
        {
            ["DevicesVersion"] = new NSString("1.6.4"),
            ["iPodPrefs"] = new NSData(prefs),
        };
        foreach (string list in Lists) entries[list] = new NSArray();
        var root = new NSDictionary();
        foreach ((string key, NSObject value) in entries) root.Add(key, value);
        return Encoding.UTF8.GetBytes(root.ToXmlPropertyList());
    }

    /// <summary>The first session's changes: the library's IDs and its hidden main playlist, which stays empty.</summary>
    internal static byte[] FirstOperation(PhoneLibrary library, string deviceName)
    {
        // Whole seconds, like Apple's dates.
        DateTime now = DateTime.UtcNow;
        now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerSecond));
        string name = string.IsNullOrWhiteSpace(deviceName) ? "iPhone" : new string(deviceName.Where(c => !char.IsControl(c)).Take(60).ToArray());
        return Write(library,
        [
            Dict(("operation", "insert_playlist"), ("pid", library.PrimaryContainerId),
                ("container", Dict(("is_hidden", true), ("name", name), ("date_created", now), ("date_modified", now))),
                ("container_ui", Dict(("is_reversed", false), ("album_field_order", 0L), ("shuffle_items", false),
                    ("play_order", 1L), ("repeat_mode", 0L), ("has_been_shuffled", false))),
                ("item_to_container", new NSArray())),
        ]);
    }
}
