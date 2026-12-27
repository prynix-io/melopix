using System.IO;

namespace MeloPix.Services;

/// <summary>What copying needs from the phone. All of it only reads.</summary>
public interface IPhotoSource
{
    /// <summary>The file's size, or null when it is not on the phone.</summary>
    long? FindSize(string path);
    /// <summary>The names in a folder, or none when there is no such folder.</summary>
    IReadOnlyList<string> Names(string folder);
    void Read(string path, Stream output, CancellationToken stop, Action<long>? read);
}

/// <summary>
/// <paramref name="Copied"/> and <paramref name="Skipped"/> count photos; a Live Photo with its video is one.
/// <paramref name="Missing"/> are photos whose file is not on the phone, for example because only iCloud has it.
/// </summary>
public sealed record CopyOutcome(int Copied, int Skipped, IReadOnlyList<PhonePhoto> Missing, Exception? Error)
{
    public int Files { get; init; }
    public long Bytes { get; init; }
}

/// <summary>Copies photos to a folder on this PC. Files that are already there are never overwritten.</summary>
public sealed class PhotoCopier(IPhotoSource phone, bool keepOriginals = false, Func<string, long>? freeBytes = null)
{
    private const string Unfinished = ".part";
    private readonly Func<string, long> _freeBytes = freeBytes ?? (folder => new DriveInfo(Path.GetFullPath(folder)).AvailableFreeSpace);

    private sealed record Part(string PhonePath, long Size, Func<string, string> Name);

    /// <summary>Copies one by one until done, stopped or failed. <paramref name="progress"/> gets the photo's index and the bytes of it read so far.</summary>
    public CopyOutcome Copy(IReadOnlyList<PhonePhoto> photos, string target, Action<int, long>? progress = null, CancellationToken stop = default)
    {
        int copied = 0, skipped = 0, files = 0;
        long bytes = 0;
        var missing = new List<PhonePhoto>();
        ILookup<long, string>? before = null;
        var added = new Dictionary<long, List<string>>();
        CopyOutcome Outcome(Exception? error) => new(copied, skipped, missing, error) { Files = files, Bytes = bytes };
        try
        {
            for (int i = 0; i < photos.Count; i++)
            {
                if (stop.IsCancellationRequested) break;
                PhonePhoto photo = photos[i];
                int index = i;
                progress?.Invoke(index, 0);
                if (phone.FindSize(photo.PhonePath) is not { } size) { missing.Add(photo); continue; }

                string folder = Path.Combine(target, PhotoNames.Folder(photo));
                List<(Part Part, string Path)> wanted = Place(photo, Parts(photo, size), folder);
                // The same photo may lie there under another name, because it went back and forth between the phone and this PC.
                if (wanted.Count > 0)
                {
                    before ??= FilesBySize(target, stop);
                    wanted.RemoveAll(w => IsSentFile(w.Part, photo, before) || before[w.Part.Size].Concat(added.GetValueOrDefault(w.Part.Size) ?? []).Any(file => HasSameContent(w.Part, file, photo, stop)));
                }
                if (wanted.Count == 0) { skipped++; continue; }

                long needed = wanted.Sum(w => w.Part.Size), done = 0;
                Directory.CreateDirectory(folder);
                if (_freeBytes(folder) is var free && free < needed) throw new PcFullException(needed, free);
                foreach ((Part part, string path) in wanted)
                {
                    CopyFile(part, path, photo.Taken, read => progress?.Invoke(index, done + read), stop);
                    done += part.Size;
                    files++;
                    if (!added.TryGetValue(part.Size, out List<string>? same)) added[part.Size] = same = [];
                    same.Add(path);
                    bytes += part.Size;
                }
                copied++;
            }
            return Outcome(null);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return Outcome(null); }
        catch (Exception ex) { return Outcome(ex); }
    }

    /// <summary>
    /// The photo as Photos shows it, under its own name. The Camera app itself improves most photos and keeps the picture
    /// from before; that one is only wanted when asked for, as "IMG_1234_original".
    /// </summary>
    private List<Part> Parts(PhonePhoto photo, long size)
    {
        string? still = null, video = null;
        // /DCIM/111APPLE/IMG_1234.HEIC keeps its finished version in /PhotoData/Mutations/DCIM/111APPLE/IMG_1234/Adjustments.
        string edits = "/PhotoData/Mutations" + photo.PhonePath[..photo.PhonePath.LastIndexOf('.')] + "/Adjustments";
        if (photo.MayBeEdited)
            foreach (string name in phone.Names(edits).Where(n => n.StartsWith("FullSizeRender.", StringComparison.OrdinalIgnoreCase)))
                if (Path.GetExtension(name).ToLowerInvariant() is ".mov" or ".mp4" or ".m4v") video = $"{edits}/{name}";
                else still = $"{edits}/{name}";

        var parts = new List<Part>();
        // Beside an edited video lies a still picture of it, which is not worth a file.
        Add(photo.PhonePath, size, photo.IsVideo ? video : still, PhotoNames.Extension(photo));
        string moving = Path.ChangeExtension(photo.PhonePath, ".MOV");
        if (photo.IsLive && phone.FindSize(moving) is { } length) Add(moving, length, video, ".MOV");
        return parts;

        void Add(string original, long originalSize, string? seen, string ending)
        {
            if (seen is null || phone.FindSize(seen) is not { } seenSize)
            {
                parts.Add(new(original, originalSize, stem => stem + ending));
                return;
            }
            string seenEnding = Path.GetExtension(seen).Equals(ending, StringComparison.OrdinalIgnoreCase) ? ending : Path.GetExtension(seen).ToUpperInvariant();
            parts.Add(new(seen, seenSize, stem => stem + seenEnding));
            if (keepOriginals) parts.Add(new(original, originalSize, stem => stem + "_original" + ending));
        }
    }

    /// <summary>
    /// Finds the first free name for the photo and all that belongs to it, and returns what is not there yet.
    /// The same size and time means the same photo; anything else with that name is another one.
    /// </summary>
    private static List<(Part, string)> Place(PhonePhoto photo, List<Part> parts, string folder)
    {
        string stem = PhotoNames.Stem(photo);
        for (int number = 1; ; number++)
        {
            var files = parts.Select(p => (Part: p, File: new FileInfo(Path.Combine(folder, p.Name(PhotoNames.Numbered(stem, number)))))).ToList();
            if (files.Any(f => Directory.Exists(f.File.FullName) || f.File.Exists && !IsSame(f.File, f.Part, photo))) continue;
            return files.Where(f => !f.File.Exists).Select(f => (f.Part, f.File.FullName)).ToList();
        }
    }

    private static ILookup<long, string> FilesBySize(string target, CancellationToken stop)
    {
        if (!Directory.Exists(target)) return Enumerable.Empty<string>().ToLookup(_ => 0L);
        var all = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        return new DirectoryInfo(target).EnumerateFiles("*", all).TakeWhile(_ => !stop.IsCancellationRequested).Where(f => PhotoKinds.Fits(f.Name))
            .Select(f => (f.Length, f.FullName)).ToLookup(f => f.Length, f => f.FullName);
    }

    /// <summary>
    /// The phone's copy of a photo sent from this PC can differ from the file here: a date was added, or the phone rewrote it.
    /// The file is still the same photo, unless the photo was edited on the phone since; then the edit is another file there.
    /// </summary>
    private static bool IsSentFile(Part part, PhonePhoto photo, ILookup<long, string> files) =>
        part.PhonePath == photo.PhonePath && photo.SentFrom is { } sent && files[sent.Size].Any(file => IsNear(File.GetLastWriteTimeUtc(file), sent.Time.UtcDateTime));

    /// <summary>Compares byte by byte. Where the time agrees too, the first part is proof enough.</summary>
    private bool HasSameContent(Part part, string path, PhonePhoto photo, CancellationToken stop)
    {
        FileStream file;
        try { file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        using (file)
        {
            var compare = new CompareStream(file, IsSame(new FileInfo(path), part, photo) ? 256 * 1024 : long.MaxValue);
            try { phone.Read(part.PhonePath, compare, stop, null); }
            catch (CompareStream.Decided) { }
            return compare.IsSame;
        }
    }

    // Memory cards keep times to two seconds.
    private static bool IsSame(FileInfo file, Part part, PhonePhoto photo) =>
        file.Length == part.Size && IsNear(file.LastWriteTimeUtc, FileTime(photo.Taken));

    private static bool IsNear(DateTime a, DateTime b) => (a - b).Duration() <= TimeSpan.FromSeconds(2);

    // Windows can't store times before 1601, and memory cards none before 1980.
    private static DateTime FileTime(DateTimeOffset taken) =>
        taken.Year < 1981 ? new DateTime(1981, 1, 1, 0, 0, 0, DateTimeKind.Utc) : taken.UtcDateTime;

    private void CopyFile(Part part, string path, DateTimeOffset taken, Action<long> read, CancellationToken stop)
    {
        string unfinished = path + Unfinished;
        try
        {
            // Left over from an earlier try that was cut off. Only this program uses the ending.
            using (FileStream output = File.Create(unfinished)) phone.Read(part.PhonePath, output, stop, read);
            if (new FileInfo(unfinished).Length != part.Size) throw new PhoneException("Arrived incomplete: " + part.PhonePath);
            File.SetCreationTimeUtc(unfinished, FileTime(taken));
            File.SetLastWriteTimeUtc(unfinished, FileTime(taken));
            File.Move(unfinished, path, overwrite: false);
        }
        catch
        {
            try { File.Delete(unfinished); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }
}

public sealed class PcFullException(long needed, long free) : IOException($"Not enough space on this PC: {needed} needed, {free} free")
{
    public long Needed { get; } = needed;
    public long Free { get; } = free;
}

/// <summary>Takes what is written to it as a question: is it the same as this file? Ends the writing as soon as that is clear.</summary>
internal sealed class CompareStream(Stream file, long enough) : Stream
{
    public sealed class Decided : Exception;

    private readonly byte[] _buffer = new byte[81920];
    private long _read;

    public bool IsSame { get; private set; } = true;

    public override void Write(ReadOnlySpan<byte> bytes)
    {
        while (bytes.Length > 0)
        {
            int count = file.ReadAtLeast(_buffer.AsSpan(0, Math.Min(bytes.Length, _buffer.Length)), Math.Min(bytes.Length, _buffer.Length), throwOnEndOfStream: false);
            if (count == 0 || !bytes[..count].SequenceEqual(_buffer.AsSpan(0, count)))
            {
                IsSame = false;
                throw new Decided();
            }
            bytes = bytes[count..];
            _read += count;
        }
        if (_read >= enough) throw new Decided();
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
    public override void Flush() { }
    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}
