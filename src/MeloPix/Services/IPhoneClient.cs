using System.Diagnostics;
using System.IO;

namespace MeloPix.Services;

public sealed record PhoneSnapshot(string Name, string IosVersion, long FreeBytes, IReadOnlyList<PhoneSong> Songs)
{
    /// <summary>"iPhone", "iPad" or "iPod", as Apple's driver names it.</summary>
    public string? Device { get; init; }
}

/// <summary>
/// What the phone holds after a send. <paramref name="Arrived"/> has one entry per song and is true only when the
/// song was read back from the phone. <paramref name="LostSongs"/> are songs that were there before and are not now.
/// </summary>
public sealed record SendOutcome(IReadOnlyList<bool> Arrived, IReadOnlyList<PhoneSong> LostSongs, Exception? Error);

public interface IPhoneClient
{
    /// <summary>The connected phone's ID. Cheap enough to poll. Throws PhoneException when there is none to use.</summary>
    string FindPhone();
    PhoneSnapshot Read();
    /// <summary>Copies the audio of a song to a file on this PC. Nothing changes on the phone.</summary>
    void CopySong(PhoneSong song, string path, CancellationToken stop);
    /// <summary>Makes a phone that no computer has synced ready for songs. Returns once the phone shows that it is.</summary>
    void Prepare();
    SendOutcome Send(IReadOnlyList<OutgoingSong> songs, Action<int, long> progress);
    /// <summary>
    /// Renames songs on the phone one at a time and stops at the first problem. <paramref name="progress"/> gets the
    /// index being saved. Stopping through <paramref name="stop"/> takes effect between two songs.
    /// </summary>
    EditOutcome Edit(IReadOnlyList<PhoneEdit> edits, Action<int> progress, CancellationToken stop);
    /// <summary>
    /// Deletes songs from the phone in groups of <see cref="DeleteGroup"/> and stops at the first problem.
    /// <paramref name="progress"/> gets the number deleted so far. Stopping takes effect between two groups.
    /// </summary>
    DeleteOutcome Delete(IReadOnlyList<PhoneSong> songs, Action<int> progress, CancellationToken stop);

    const int DeleteGroup = 20;
}

public sealed class AppleIPhoneClient(Action<string> log) : IPhoneClient
{
    public string FindPhone()
    {
        using AppleDevice device = AppleDevice.Open();
        return device.Id;
    }

    public PhoneSnapshot Read()
    {
        using AppleDevice device = AppleDevice.Open();
        (string name, string ios) = device.Describe();
        try
        {
            using PhoneFiles files = device.OpenFiles();
            return new PhoneSnapshot(name, ios, files.FreeBytes(), PhoneLibrary.Read(files).Songs) { Device = device.Kind };
        }
        catch (PhoneException ex)
        {
            // The message has to say "iPad" for an iPad.
            ex.Device ??= device.Kind;
            throw;
        }
    }

    public void CopySong(PhoneSong song, string path, CancellationToken stop)
    {
        using AppleDevice device = AppleDevice.Open();
        using PhoneFiles files = device.OpenFiles();
        using FileStream copy = File.Create(path);
        files.Read("/" + song.File, copy, stop);
    }

    public void Prepare()
    {
        RefuseOtherApps();
        using (AppleDevice device = AppleDevice.Open())
        {
            (string name, _) = device.Describe();
            log($"preparing a {device.Kind}");
            try { new MusicSender(device, log).Prepare(name); }
            catch (Exception ex)
            {
                log($"preparing failed: {ex}");
                throw;
            }
        }
        // The phone can need a moment to write its database.
        for (int left = 5; ; left--)
        {
            try
            {
                ReadLibrary();
                return;
            }
            catch (PhoneException ex) when (left > 1)
            {
                log($"not ready yet: {ex.Message}");
                Thread.Sleep(2000);
            }
        }
    }

    public SendOutcome Send(IReadOnlyList<OutgoingSong> songs, Action<int, long> progress)
    {
        RefuseOtherApps();
        IReadOnlyList<PhoneSong> before = Read().Songs;
        Exception? error = null;
        IReadOnlyList<long> ids;
        using (AppleDevice device = AppleDevice.Open())
        {
            var sender = new MusicSender(device, log);
            try { sender.Send(songs, progress); }
            catch (Exception ex)
            {
                log($"send failed: {ex}");
                error = ex;
            }
            ids = sender.SongIds;
        }
        // Nothing was changed on the phone yet, so there is nothing to check.
        if (ids.Count == 0) return new SendOutcome(songs.Select(_ => false).ToList(), [], error);

        try { return Verify(songs, ids, before, error); }
        catch (PhoneException ex)
        {
            log($"could not read the phone back: {ex.Message}");
            return new SendOutcome(songs.Select(_ => false).ToList(), [], error ?? ex);
        }
    }

    private static SendOutcome Verify(IReadOnlyList<OutgoingSong> songs, IReadOnlyList<long> ids, IReadOnlyList<PhoneSong> before, Exception? error)
    {
        using AppleDevice device = AppleDevice.Open();
        using PhoneFiles files = device.OpenFiles();
        Dictionary<long, PhoneSong> now = PhoneLibrary.Read(files).Songs.ToDictionary(s => s.Id);
        List<bool> arrived = songs.Select((song, i) =>
            now.TryGetValue(ids[i], out PhoneSong? stored) && stored.File != ""
            && files.Info("/" + stored.File)?.GetValueOrDefault("st_size") == new FileInfo(song.Path).Length.ToString()).ToList();
        return new SendOutcome(arrived, before.Where(s => s.IsOnPhone && !now.ContainsKey(s.Id)).ToList(), error);
    }

    public EditOutcome Edit(IReadOnlyList<PhoneEdit> edits, Action<int> progress, CancellationToken stop)
    {
        int saved = 0;
        try
        {
            RefuseOtherApps();
            PhoneLibrary library = ReadLibrary();
            foreach (PhoneEdit edit in edits)
            {
                if (stop.IsCancellationRequested) break;
                progress(saved);
                PhoneSong? stored = library.Songs.FirstOrDefault(s => s.Id == edit.Song.Id);
                if (stored is null || !stored.HasSameNames(edit.Song)) throw new PhoneException(PhoneProblem.SongChanged, $"'{edit.Song.Title}' is no longer as it was shown");

                // The old names go to the log, so an edit can be undone by hand.
                log($"editing {stored} to {edit.Change}");
                Exception? error = null;
                using (AppleDevice device = AppleDevice.Open())
                {
                    try { new MusicSender(device, log).Edit(stored.Id, edit.Change, library); }
                    catch (Exception ex) { error = ex; }
                }
                // What the phone holds decides, not how the session ended.
                PhoneLibrary after = ReadLibrary();
                if (EditCheck.Unexpected(library, after, stored.Id) is { Count: > 0 } others)
                    throw new PhoneException(PhoneProblem.OtherSongsChanged, "Other names changed too: " + string.Join(", ", others)) { Detail = others[0] };
                bool applied = EditCheck.IsApplied(after.Songs.Single(s => s.Id == stored.Id), edit.Change);
                if (applied) saved++;
                if (error is not null) throw error;
                if (!applied) throw new PhoneException("The iPhone did not take the change");
                library = after;
            }
            return new EditOutcome(saved, null);
        }
        catch (Exception ex)
        {
            log($"edit stopped after {saved} of {edits.Count}: {ex}");
            return new EditOutcome(saved, ex);
        }
    }

    public DeleteOutcome Delete(IReadOnlyList<PhoneSong> songs, Action<int> progress, CancellationToken stop)
    {
        var deleted = new List<PhoneSong>();
        try
        {
            RefuseOtherApps();
            PhoneLibrary library = ReadLibrary();
            // Songs without audio block every session that leaves them behind, so they all go first.
            int silent = songs.Count(s => s.File == "");
            foreach (PhoneSong[] group in songs.OrderBy(s => s.File != "").Chunk(Math.Max(IPhoneClient.DeleteGroup, silent)))
            {
                if (stop.IsCancellationRequested) break;
                progress(deleted.Count);
                HashSet<long> ids = group.Select(s => s.Id).ToHashSet();
                foreach (PhoneSong song in group)
                    if (library.Songs.FirstOrDefault(s => s.Id == song.Id) is not { } stored || !stored.HasSameNames(song))
                        throw new PhoneException(PhoneProblem.SongChanged, $"'{song.Title}' is no longer as it was shown");

                foreach (PhoneSong song in group) log($"deleting {song}");
                Exception? error = null;
                using (AppleDevice device = AppleDevice.Open())
                {
                    try { new MusicSender(device, log).Delete(ids, library); }
                    catch (Exception ex) { error = ex; }
                }
                // What the phone holds decides, not how the session ended.
                PhoneLibrary after = ReadLibrary();
                HashSet<long> left = after.Songs.Select(s => s.Id).ToHashSet();
                deleted.AddRange(group.Where(s => !left.Contains(s.Id)));
                log($"deleted {group.Count(s => !left.Contains(s.Id))} of {group.Length}; {after.Songs.Count} songs left");
                if (EditCheck.Unexpected(library, after, ids) is { Count: > 0 } others)
                    throw new PhoneException(PhoneProblem.OtherSongsChanged, "Other songs changed too: " + string.Join(", ", others)) { Detail = others[0] };
                if (error is not null) throw error;
                if (ids.Overlaps(left)) throw new PhoneException("The iPhone did not delete every song");
                library = after;
            }
            return new DeleteOutcome(deleted, null);
        }
        catch (Exception ex)
        {
            log($"delete stopped after {deleted.Count} of {songs.Count}: {ex}");
            return new DeleteOutcome(deleted, ex);
        }
    }

    private static PhoneLibrary ReadLibrary()
    {
        using AppleDevice device = AppleDevice.Open();
        using PhoneFiles files = device.OpenFiles();
        return PhoneLibrary.Read(files);
    }

    // iTunes and Apple Devices sync on their own; two computers' worth of changes at once is asking for trouble.
    private static void RefuseOtherApps()
    {
        if (new[] { "iTunes", "AppleDevices" }.Any(IsRunning))
            throw new PhoneException(PhoneProblem.OtherAppOpen, "iTunes or Apple Devices is open");
    }

    private static bool IsRunning(string name)
    {
        Process[] found = Process.GetProcessesByName(name);
        foreach (Process process in found) process.Dispose();
        return found.Length > 0;
    }
}
