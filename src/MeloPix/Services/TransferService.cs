using System.IO;

namespace MeloPix.Services;

/// <summary>Stopped songs were left out because the user stopped the send. Nothing of them is on the phone.</summary>
public enum SongResult { Sent, Duplicate, Failed, Stopped }

public sealed record SongOutcome(SongResult Result, Exception? Error = null);

/// <summary>Fraction is 0 to 1 over the whole batch. Index is the song being sent. After it, LeftInGroup more follow even when the user stops.</summary>
public sealed record TransferProgress(int Index, double Fraction, int LeftInGroup);

public sealed record TransferReport(IReadOnlyList<SongOutcome> Songs, IReadOnlyList<PhoneSong> LostSongs);

/// <summary>Thrown before anything is sent.</summary>
public sealed class NotEnoughSpaceException(long needed, long free) : Exception($"Needs {needed} bytes, {free} free")
{
    public long Needed { get; } = needed;
    public long Free { get; } = free;
}

/// <summary>Sends a batch: skips duplicates, tags copies, sends in groups and reports what really arrived.</summary>
public sealed class TransferService(IPhoneClient phone)
{
    // The phone lists a whole group before the audio arrives, so a group cannot be cut short without leaving songs that
    // do not play. Stopping waits for the end of the group, which a small group keeps to seconds.
    internal const int GroupSize = 20;
    private const long SpareBytes = 200L * 1024 * 1024;

    public TransferReport Send(IReadOnlyList<SongInfo> songs, IProgress<TransferProgress> progress, CancellationToken stop = default)
    {
        PhoneSnapshot snapshot = phone.Read();
        long needed = songs.Sum(s => File.Exists(s.Path) ? new FileInfo(s.Path).Length : 0) + SpareBytes;
        if (needed > snapshot.FreeBytes) throw new NotEnoughSpaceException(needed, snapshot.FreeBytes);

        var results = new SongOutcome?[songs.Count];
        var lost = new List<PhoneSong>();
        var known = new DuplicateFinder(snapshot.Songs.Where(s => s.IsOnPhone).ToList());
        var toSend = new List<int>();
        for (int i = 0; i < songs.Count; i++)
        {
            string artist = songs[i].Artist.Trim() is { Length: > 0 } name ? name : TagService.UnknownArtist;
            if (known.Contains(songs[i].Title, artist, songs[i].Duration)) { results[i] = new SongOutcome(SongResult.Duplicate); continue; }
            known.Add(songs[i].Title, artist, songs[i].Duration);
            toSend.Add(i);
        }

        long totalBytes = Math.Max(1, toSend.Sum(i => File.Exists(songs[i].Path) ? new FileInfo(songs[i].Path).Length : 0));
        long doneBytes = 0;
        Exception? stopped = null;
        foreach (int[] group in toSend.Chunk(GroupSize))
        {
            if (stopped is not null)
            {
                foreach (int i in group) results[i] = new SongOutcome(SongResult.Failed, stopped);
                continue;
            }
            if (stop.IsCancellationRequested)
            {
                foreach (int i in group) results[i] = new SongOutcome(SongResult.Stopped);
                continue;
            }
            string folder = Directory.CreateTempSubdirectory("MeloPix").FullName;
            try
            {
                var ready = new List<(int Index, OutgoingSong Song)>();
                foreach (int i in group)
                {
                    if (stop.IsCancellationRequested) break;
                    try { ready.Add((i, TagService.PrepareCopy(songs[i], folder))); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                    {
                        results[i] = new SongOutcome(SongResult.Failed, ex);
                    }
                }
                if (stop.IsCancellationRequested)
                {
                    foreach (int i in group) results[i] ??= new SongOutcome(SongResult.Stopped);
                    continue;
                }
                if (ready.Count == 0) continue;

                long[] sizes = ready.Select(r => new FileInfo(r.Song.Path).Length).ToArray();
                SendOutcome outcome = phone.Send(ready.Select(r => r.Song).ToList(), (at, bytes) =>
                    progress.Report(new TransferProgress(ready[at].Index,
                        Math.Min(1, (doneBytes + sizes.Take(at).Sum() + bytes) / (double)totalBytes), ready.Count - at - 1)));
                doneBytes += sizes.Sum();
                lost.AddRange(outcome.LostSongs);
                for (int at = 0; at < ready.Count; at++)
                    results[ready[at].Index] = outcome.Arrived[at]
                        ? new SongOutcome(SongResult.Sent)
                        : new SongOutcome(SongResult.Failed, outcome.Error ?? new PhoneException("The song was not found on the iPhone afterwards"));
                if (outcome.LostSongs.Count > 0) stopped = new PhoneException("Songs disappeared from the iPhone; stopped");
                else stopped = outcome.Error;
            }
            catch (Exception ex) when (ex is PhoneException or IOException or TimeoutException)
            {
                stopped = ex;
                foreach (int i in group) results[i] ??= new SongOutcome(SongResult.Failed, ex);
            }
            finally
            {
                try { Directory.Delete(folder, recursive: true); }
                catch (IOException) { /* Windows clears its temp folder itself. */ }
            }
        }
        return new TransferReport(results.Select(r => r!).ToList(), lost);
    }
}
