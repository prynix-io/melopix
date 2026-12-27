using System.IO;
using System.Security.Cryptography;
using Claunia.PropertyList;
using static MeloPix.Services.OperationFile;

namespace MeloPix.Services;

public sealed record SentSong(OutgoingSong Song, long Id, string PhonePath);

/// <summary>
/// Adds, renames or removes songs in the iPhone's Music app through the phone's own import. The session is always a
/// "delta" (type 1), so only songs named in it are touched. Type 2 would make the phone drop every synced song that is
/// not sent again.
/// </summary>
public sealed class MusicSender(AppleDevice device, Action<string> log)
{
    private const string Staging = "/iTunes_Control/Sync/Media";
    private const string OperationPath = Staging + "/Sync_00000000.plist";
    private const string SignaturePath = OperationPath + ".cig";
    private const string Airlock = "/Airlock/Media";
    private const int Session = 2;
    private const int AudioPart = 1;
    private const int Unavailable = 16;

    /// <summary>The IDs planned for the songs, in order. Set before the phone is changed, so a failed run can be checked.</summary>
    public IReadOnlyList<long> SongIds { get; private set; } = [];

    /// <summary>
    /// Runs the session. <paramref name="progress"/> gets the song's index and its bytes sent so far. With <paramref name="rehearse"/> it stops after the phone has accepted the request and
    /// before anything is written to it.
    /// </summary>
    public IReadOnlyList<SentSong> Send(IReadOnlyList<OutgoingSong> songs, Action<int, long>? progress = null, bool rehearse = false)
    {
        IReadOnlyList<SentSong> sent = [];
        Run(library =>
        {
            (byte[] operation, IReadOnlyList<long> ids) = AddSongs(library, songs);
            return (operation, ids);
        }, rehearse, (files, link, library) =>
        {
            NSDictionary manifest = WaitFor(link, Session, "AssetManifest");
            sent = Upload(files, link, library, songs, SongIds, manifest, progress);
        });
        return sent;
    }

    /// <summary>
    /// Renames one song that is already on the phone. Its audio is not touched. <paramref name="known"/> saves reading
    /// the library again right after the previous edit; the session stops if the phone has moved on since.
    /// </summary>
    public void Edit(long id, SongEdit edit, PhoneLibrary? known = null, bool rehearse = false) =>
        Run(library => (EditSong(library, id, edit), [id]), rehearse, FinishWithoutAudio, known);

    /// <summary>
    /// Removes songs in one go. They need a cable that stays connected: cut off halfway, the phone can keep a song in its
    /// list whose audio is gone already.
    /// </summary>
    public void Delete(IReadOnlyCollection<long> ids, PhoneLibrary? known = null, bool rehearse = false) =>
        Run(library => (DeleteSongs(library, ids), ids.ToList()), rehearse, FinishWithoutAudio, known, ids);

    private void FinishWithoutAudio(PhoneFiles files, SyncLink link, PhoneLibrary library)
    {
        // Without new audio the phone may finish straight away. It asks only for covers of songs it already has.
        (string command, NSDictionary parameters) = WaitForAny(link, Session, "AssetManifest", "SyncFinished");
        if (command == "AssetManifest") Finish(link, library, Wanted(parameters));
    }

    private void Run(Func<PhoneLibrary, (byte[] Operation, IReadOnlyList<long> Ids)> plan, bool rehearse,
        Action<PhoneFiles, SyncLink, PhoneLibrary> complete, PhoneLibrary? known = null, IReadOnlyCollection<long>? removing = null)
    {
        using PhoneFiles files = device.OpenFiles();
        IReadOnlyList<string> leftovers = files.Exists(Staging) ? files.List(Staging) : [];
        if (leftovers.Count > 0) throw new PhoneException(PhoneProblem.LeftoverSync, "Another sync left files on the iPhone: " + string.Join(", ", leftovers));

        PhoneLibrary library = known ?? PhoneLibrary.Read(files);
        // The phone asks for such songs' audio in every session, and one without it could lose them. Removing them is the cure.
        if (library.Songs.Where(s => s.IsSynced && s.File == "" && removing?.Contains(s.Id) != true).Select(s => s.Title).ToList() is { Count: > 0 } silent)
            throw new PhoneException(PhoneProblem.SongsWithoutAudio, $"{silent.Count} songs on the iPhone have no audio file")
                { Detail = string.Join(", ", silent) };
        (byte[] operation, IReadOnlyList<long> ids) = plan(library);
        log($"library: {library.Songs.Count} songs, anchor {library.Anchor}");

        using SyncLink link = device.OpenSyncLink();
        byte[] signature = Begin(link, library).Sign(operation);
        if (rehearse) return;

        SongIds = ids;
        files.EnsureFolder("/iTunes_Control/Sync");
        files.EnsureFolder(Staging);
        Stage(files, operation, signature);
        FinishMetadata(link, library);
        complete(files, link, library);
    }

    /// <summary>
    /// Makes a phone no computer has synced ready for songs, without sending any. It writes the library's identity and
    /// runs one delta session. Nothing is written before the phone has accepted the session and reported anchor 0.
    /// </summary>
    public void Prepare(string deviceName)
    {
        using PhoneFiles files = device.OpenFiles();
        if (NewDevice.Obstacle(files) is { } obstacle) throw obstacle;
        if (files.Exists(Staging) && files.List(Staging) is { Count: > 0 } leftovers)
            throw new PhoneException(PhoneProblem.LeftoverSync, "Another sync left files on the iPhone: " + string.Join(", ", leftovers));

        // An earlier try may have been cut off after writing the identity. Then that one stays.
        byte[]? existing = files.Exists(NewDevice.Prefs) ? files.ReadAll(NewDevice.Prefs) : null;
        byte[] prefs = existing ?? NewDevice.CreateNewPrefs();

        var used = new HashSet<long>();
        var library = new PhoneLibrary
        {
            Anchor = 0, DatabaseId = NewId(used), PrimaryContainerId = NewId(used), LibraryId = PhoneLibrary.ReadLibraryId(prefs),
            Songs = [], UsedIds = used, Albums = new Dictionary<(string, string), long>(), Artists = new Dictionary<string, long>(),
        };
        byte[] operation = NewDevice.FirstOperation(library, deviceName);

        using SyncLink link = device.OpenSyncLink();
        byte[] signature = Begin(link, library).Sign(operation);
        if (existing is null) files.WriteNewWhole(NewDevice.Prefs, prefs);
        if (!files.Exists(NewDevice.PrefsList)) files.WriteNewWhole(NewDevice.PrefsList, NewDevice.CreatePrefsList(prefs));
        files.EnsureFolder("/iTunes_Control/Sync");
        files.EnsureFolder(Staging);
        Stage(files, operation, signature);
        FinishMetadata(link, library);
        FinishWithoutAudio(files, link, library);
        log("the device is prepared");
    }

    private OperationSigner Begin(SyncLink link, PhoneLibrary library)
    {
        link.Send("Ping", 1);
        CheckAllowed(WaitFor(link, 1, "SyncAllowed"));
        link.Send("RequestingSync", Session, Request(library));
        NSDictionary ready = WaitFor(link, Session, "ReadyForSync");

        string? anchor = Text(Child(ready, "DataclassAnchors"), "Media");
        if (anchor != library.Anchor.ToString()) throw new PhoneException($"The iPhone reports anchor {anchor}, its database says {library.Anchor}");
        if (Child(ready, "DeviceInfo") is not { } deviceInfo || !deviceInfo.TryGetValue("Grappa", out NSObject? grappa))
            throw new PhoneException("The iPhone sent no sync handshake");
        var signer = new OperationSigner(((NSData)grappa).Bytes);
        log("the iPhone accepted the request");
        return signer;
    }

    private static void FinishMetadata(SyncLink link, PhoneLibrary library) =>
        link.Send("FinishedSyncingMetadata", Session, Dict(
            ("DataclassAnchors", Anchors(library.Anchor + 1)),
            ("SyncTypes", Dict(("Media", 1L), ("Book", 0L), ("Keybag", 1L)))));

    private Dictionary<string, int> Wanted(NSDictionary manifest)
    {
        var wanted = new Dictionary<string, int>();
        foreach (NSObject entry in (NSArray)(Child(manifest, "AssetManifest") ?? manifest)["Media"])
        {
            var asset = (NSDictionary)entry;
            wanted[Text(asset, "AssetID")!] = Number(Child(asset, "Variant"), "AssetParts") ?? 0;
        }
        log($"the iPhone asks for {wanted.Count} asset(s)");
        return wanted;
    }

    private IReadOnlyList<SentSong> Upload(PhoneFiles files, SyncLink link, PhoneLibrary library,
        IReadOnlyList<OutgoingSong> songs, IReadOnlyList<long> ids, NSDictionary manifest, Action<int, long>? progress)
    {
        Dictionary<string, int> wanted = Wanted(manifest);
        var sent = new List<SentSong>();
        var paths = library.Songs.Select(s => s.File).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // A newly prepared phone has no music folder yet. It creates the one a song names.
        List<string> folders = files.Exists("/iTunes_Control/Music")
            ? files.List("/iTunes_Control/Music").Where(n => n.Length == 3 && n[0] == 'F').ToList() : [];
        if (folders.Count == 0) folders.Add("F00");
        for (int i = 0; i < songs.Count; i++)
        {
            int index = i;
            string id = ids[i].ToString();
            if (!wanted.Remove(id, out int parts) || (parts & AudioPart) == 0)
                throw new PhoneException($"The iPhone did not ask for the audio of '{songs[i].Title}'");
            using (FileStream audio = File.OpenRead(songs[i].Path))
            {
                files.WriteNew($"{Airlock}/{id}.mp3", audio, total =>
                {
                    link.KeepAlive(Session);
                    progress?.Invoke(index, total);
                });
                if (files.Size($"{Airlock}/{id}.mp3") != audio.Length) throw new PhoneException($"'{songs[i].Title}' arrived incomplete");
            }
            files.RenameNew($"{Airlock}/{id}.mp3", $"{Airlock}/{id}");
            string path = FreePath(files, folders, paths);
            link.Send("FileComplete", Session, Dict(("AssetID", id), ("Dataclass", "Media"), ("AssetPath", path)));
            sent.Add(new SentSong(songs[i], ids[i], path));
            log($"uploaded '{songs[i].Title}' to {path}");
        }

        Finish(link, library, wanted);
        return sent;
    }

    private void Finish(SyncLink link, PhoneLibrary library, Dictionary<string, int> wanted)
    {
        // The phone also asks for covers and Genius data of songs it already has. Decline only those. A request for
        // the audio of an existing song is left unanswered: refusing it could make the phone drop the song.
        bool unanswered = false;
        foreach ((string id, int parts) in wanted)
        {
            bool decline = long.TryParse(id, out long number) && library.UsedIds.Contains(number)
                && parts != 0 && (parts & AudioPart) == 0;
            if (decline)
                link.Send("FileError", Session, Dict(("AssetID", id), ("Dataclass", "Media"), ("ErrorCode", (long)Unavailable), ("ErrorIsVisible", false)));
            else
                unanswered = true;
            log($"other asset {id}: parts {parts}, {(decline ? "declined" : "left unanswered")}");
        }

        try { WaitFor(link, Session, "SyncFinished"); }
        catch (TimeoutException) when (unanswered) { log("closing with requests left open"); }
    }

    private static string FreePath(PhoneFiles files, List<string> folders, HashSet<string> taken)
    {
        while (true)
        {
            string folder = folders[RandomNumberGenerator.GetInt32(folders.Count)];
            string path = $"iTunes_Control/Music/{folder}/{RandomNumberGenerator.GetString("ABCDEFGHIJKLMNOPQRSTUVWXYZ", 4)}.mp3";
            if (!files.Exists("/" + path) && taken.Add(path)) return path;
        }
    }

    private void Stage(PhoneFiles files, byte[] operation, byte[] signature)
    {
        var written = new List<string>();
        try
        {
            foreach ((string path, byte[] bytes) in new[] { (OperationPath, operation), (SignaturePath, signature) })
            {
                if (files.Exists(path)) throw new PhoneException("Already exists on the iPhone: " + path);
                written.Add(path);
                files.WriteNew(path, new MemoryStream(bytes));
                if (!files.ReadAll(path).AsSpan().SequenceEqual(bytes)) throw new PhoneException("Read back differs: " + path);
            }
        }
        catch
        {
            // Nothing has been imported yet, so take our own files away again; otherwise they block the next sync.
            foreach (string path in written)
                try { files.Remove(path); }
                catch (PhoneException ex) { log("could not clean up: " + ex.Message); }
            throw;
        }
    }

    private NSDictionary WaitFor(SyncLink link, int session, string command) => WaitForAny(link, session, command).Parameters;

    private (string Command, NSDictionary Parameters) WaitForAny(SyncLink link, int session, params string[] commands)
    {
        DateTime end = DateTime.UtcNow.AddMinutes(2);
        while (DateTime.UtcNow < end)
        {
            if (link.Receive(TimeSpan.FromSeconds(5)) is not { } message)
            {
                link.KeepAlive(session);
                continue;
            }
            string received = Text(message, "Command") ?? "";
            NSDictionary parameters = Child(message, "Params") ?? new NSDictionary();
            if (received != "Progress") log("< " + received);
            if (commands.Contains(received)) return (received, parameters);
            switch (received)
            {
                case "Ping":
                    link.Send("Pong", session);
                    break;
                case "SyncFailed":
                    throw new PhoneException($"The iPhone refused the sync (code {Number(parameters, "ErrorCode")})");
                case "SyncFinished":
                    throw new PhoneException($"The iPhone ended the sync while {commands[0]} was expected");
            }
        }
        throw new TimeoutException($"The iPhone did not send {commands[0]}");
    }

    private static void CheckAllowed(NSDictionary allowed)
    {
        if (Flag(allowed, "ManualSync") == false) throw new PhoneException(PhoneProblem.SyncLibraryOn, "The iPhone does not allow syncing");
        if (Flag(allowed, "DataProtected") == true) throw new PhoneException(PhoneProblem.Locked, "The iPhone is locked");
        if (allowed.TryGetValue("DisabledAssetTypes", out NSObject? disabled) && disabled is NSArray types
            && types.Any(t => t.ToString() == "Music"))
            throw new PhoneException(PhoneProblem.SyncLibraryOn, "The iPhone takes no music from computers");
    }

    private static NSDictionary Request(PhoneLibrary library) => Dict(
        ("HostInfo", Dict(
            ("Grappa", OperationSigner.HostRequest), ("Version", "13.2.4.123"), ("LibraryID", library.LibraryId),
            ("SyncHostName", NewDevice.Owner), ("SyncedDataclasses", Strings("Media")), ("WindowsOSVersion", "10.0"),
            ("Type", "iTunes"), ("Wakeable", 0L), ("SyncedAssetTypes", Strings("Music")))),
        ("DataclassAnchors", Anchors(library.Anchor)),
        ("Dataclasses", Strings("Media", "Book", "Keybag")));

    private static NSDictionary Anchors(uint media) => Dict(("Media", media.ToString()), ("VoiceMemo", "1"));

    private static NSArray Strings(params string[] values) => new(values.Select(v => (NSObject)new NSString(v)).ToArray());

    private static NSDictionary? Child(NSDictionary? parent, string key) =>
        parent is not null && parent.TryGetValue(key, out NSObject? value) ? value as NSDictionary : null;

    private static string? Text(NSDictionary? parent, string key) =>
        parent is not null && parent.TryGetValue(key, out NSObject? value) ? value.ToString() : null;

    private static int? Number(NSDictionary? parent, string key) =>
        parent is not null && parent.TryGetValue(key, out NSObject? value) && value is NSNumber number ? number.ToInt() : null;

    private static bool? Flag(NSDictionary parent, string key) =>
        parent.TryGetValue(key, out NSObject? value) && value is NSNumber number ? number.ToBool() : null;
}
