using System.IO;
using System.Text.Json;

namespace MeloPix.Services;

/// <summary>
/// A photo that was saved on the phone, and what it was called on the PC. <paramref name="Size"/> is what was sent;
/// <paramref name="FileSize"/> is the file on the PC, which differs when a date was added on the way.
/// </summary>
public sealed record SentPhoto(string Name, long Size, DateTimeOffset Taken, DateTimeOffset At, long FileSize);

/// <summary>
/// The phone gives new names to pictures saved from a web page. This remembers the old ones, so that a photo copied back is
/// not taken for another. Each sent photo waits here until it is found in a list read from the phone.
/// </summary>
public sealed class PhotoMemory
{
    private sealed record Stored(Dictionary<string, string> Names, List<SentPhoto> Waiting)
    {
        public Dictionary<string, PcFile> Files { get; init; } = [];
        public string Folder { get; set; } = "";
    }

    // The clocks of the phone and the PC can differ.
    private static readonly TimeSpan ClockSlack = TimeSpan.FromMinutes(10), LongestWait = TimeSpan.FromDays(60);

    private readonly string? _path;
    private readonly Action<string> _log;
    private readonly Lock _lock = new();
    private readonly Stored _stored;

    /// <summary>Without a path nothing is kept after the program ends.</summary>
    public PhotoMemory(string? path = null, Action<string>? log = null)
    {
        (_path, _log) = (path, log ?? (_ => { }));
        _stored = Load() ?? new([], []);
    }

    private Stored? Load()
    {
        if (_path is null || !File.Exists(_path)) return null;
        try { return JsonSerializer.Deserialize<Stored>(File.ReadAllText(_path)) is { Names: not null, Waiting: not null } stored ? stored : null; }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            _log($"the names of sent photos can't be read: {ex.Message}");
            return null;
        }
    }

    private void Save()
    {
        if (_path is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path + ".new", JsonSerializer.Serialize(_stored));
            File.Move(_path + ".new", _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log($"the names of sent photos can't be kept: {ex.Message}"); }
    }

    /// <summary>Where photos were copied to last. Copying there again is what keeps them from being copied twice.</summary>
    public string Folder
    {
        get { lock (_lock) return _stored.Folder; }
        set { lock (_lock) { _stored.Folder = value; Save(); } }
    }

    public void Add(IEnumerable<SentPhoto> photos)
    {
        lock (_lock)
        {
            _stored.Waiting.AddRange(photos);
            Save();
        }
    }

    /// <summary>How many photos sent since then have not been seen on the phone.</summary>
    public int Unseen(DateTimeOffset since) { lock (_lock) return _stored.Waiting.Count(p => p.At >= since); }

    /// <summary>Gives photos that were sent from this PC their old names back.</summary>
    public IReadOnlyList<PhonePhoto> Apply(IReadOnlyList<PhonePhoto> photos)
    {
        lock (_lock)
        {
            bool changed = _stored.Waiting.RemoveAll(p => p.At < DateTimeOffset.Now - LongestWait) > 0;
            if (_stored.Waiting.Count > 0)
            {
                DateTimeOffset first = _stored.Waiting.Min(p => p.At) - ClockSlack;
                List<PhonePhoto> fresh = photos.Where(p => !p.IsSynced && p.Added >= first && !_stored.Names.ContainsKey(p.Id)).OrderBy(p => p.Added).ToList();
                // The same number of bytes is as good as certain. The phone rewrites some pictures; those have the date and kind left.
                changed |= Match((sent, photo) => photo.Size == sent.Size);
                changed |= Match((sent, photo) => (photo.Taken - sent.Taken).Duration() <= TimeSpan.FromSeconds(2));

                bool Match(Func<SentPhoto, PhonePhoto, bool> same) => _stored.Waiting.RemoveAll(sent =>
                {
                    int found = fresh.FindIndex(p => p.Added >= sent.At - ClockSlack && Kind(p.PhonePath) == Kind(sent.Name) && same(sent, p));
                    if (found < 0) return false;
                    _stored.Names[fresh[found].Id] = sent.Name;
                    _stored.Files[fresh[found].Id] = new(sent.FileSize, sent.Taken);
                    fresh.RemoveAt(found);
                    return true;
                }) > 0;
            }
            if (changed) Save();
            return photos.Select(p => _stored.Names.TryGetValue(p.Id, out string? name) ? p with { Name = name, SentFrom = _stored.Files.GetValueOrDefault(p.Id) } : p).ToList();
        }
    }

    private static string Kind(string name) => Path.GetExtension(name).ToLowerInvariant() is ".jpeg" ? ".jpg" : Path.GetExtension(name).ToLowerInvariant();
}
