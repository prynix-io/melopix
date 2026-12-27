using System.Diagnostics;
using System.IO;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MeloPix.Services;

namespace MeloPix;

/// <summary>A photo in the window. Its picture is fetched the first time it comes into view.</summary>
public sealed class PhotoItem(PhonePhoto photo, PhotosViewModel page) : Observable
{
    private ImageSource? _picture;
    private bool _isTicked;

    public PhonePhoto Photo { get; } = photo;
    public string Name => Photo.Name;
    public string Badge => Photo.IsVideo ? "Video" : Photo.IsLive ? "Live" : "";
    public string Hint => $"{Photo.Name}\n{Photo.Taken:d MMM yyyy HH:mm} · {Messages.Size(Photo.Size)}";
    internal bool IsAsked { get; set; }

    public ImageSource? Picture
    {
        get
        {
            if (_picture is null && !IsAsked) page.Ask(this);
            return _picture;
        }
        internal set => Set(ref _picture, value);
    }

    public bool IsTicked { get => _isTicked; set { if (Set(ref _isTicked, value)) page.Ticked(); } }

    internal void Tick(bool value) => Set(ref _isTicked, value, nameof(IsTicked));

    internal void Forget() => (_picture, IsAsked) = (null, false);
}

/// <summary>A synced album, or a month of photos taken with the phone. Named like the folder it is copied to.</summary>
public sealed class PhotoGroup : Observable
{
    public PhotoGroup(string name, bool isSynced, IReadOnlyList<PhotoItem> photos, PhotosViewModel page)
    {
        (Name, IsSynced, Photos) = (name, isSynced, photos);
        ToggleCommand = new Command(() => page.Toggle(this), () => !page.IsCopying);
    }

    public string Name { get; }
    public bool IsSynced { get; }
    public string Section => IsSynced ? "From iTunes (From My Mac)" : $"Taken or saved on {Device.Name}";
    public IReadOnlyList<PhotoItem> Photos { get; }
    public string Detail => $"{Photos.Count:N0} · {Messages.Size(Photos.Sum(p => p.Photo.Size))}";
    public ICommand ToggleCommand { get; }

    /// <summary>Null when only some photos are ticked.</summary>
    public bool? IsTicked => Photos.Count(p => p.IsTicked) is var count && count == 0 ? false : count == Photos.Count ? true : null;

    /// <summary>Beside the name above its photos.</summary>
    public string Ticked => (Photos.Count(p => p.IsTicked), Photos.Count) switch
    {
        (0, var all) => $"{all:N0} · none selected",
        var (some, all) when some == all => $"{all:N0} · all selected",
        var (some, all) => $"{some:N0} of {all:N0} selected",
    };

    internal void Refresh()
    {
        Notify(nameof(IsTicked));
        Notify(nameof(Ticked));
    }
}

/// <summary>Photos side by side.</summary>
public sealed record PhotoRow(IReadOnlyList<PhotoItem> Photos);

/// <summary>The page with the photos on the phone. It only copies them to this PC.</summary>
public sealed class PhotosViewModel : Observable
{
    private const int PicturesAtOnce = 24, MostWaiting = 200, PictureWidth = 220, MostPictures = 800;

    private readonly IPhotoClient _phone;
    private readonly SemaphoreSlim _gate;
    private readonly Func<Task> _reload;
    private readonly PhotoMemory _memory;
    private IReadOnlyList<PhonePhoto> _all = [];
    private readonly List<PhotoItem> _waiting = [];
    private readonly Queue<PhotoItem> _pictures = new();
    private List<PhotoGroup> _shown = [];
    private string? _phoneId, _loadedId;
    private CancellationTokenSource? _stop;
    private bool _isOpen, _isReading, _isCopying, _isBusyElsewhere, _keepOriginals, _isFetching;
    private string _disconnected = "", _notice = "", _failure = "", _copiedTo = "";
    private NoticeKind _noticeKind;
    private double _progress;
    private int _columns = 5;
    private PhotoGroup? _selected;

    public PhotosViewModel(IPhotoClient phone, SemaphoreSlim gate, Func<Task> reload, PhotoMemory? memory = null)
    {
        (_phone, _gate, _reload, _memory) = (phone, gate, reload, memory ?? new PhotoMemory());
        CopyCommand = new Command(() => _ = CopyAsync(), () => CanCopy);
        StopCommand = new Command(Stop, () => IsCopying && _stop is { IsCancellationRequested: false });
        RefreshCommand = new Command(() => _ = LoadAsync(again: true), () => CanRefresh);
        TickAllCommand = new Command(() => Tick(Groups.SelectMany(g => g.Photos).ToList(), true), () => HasPhotos && !IsCopying);
        ClearCommand = new Command(() => Tick(Ticks.ToList(), false), () => !IsCopying && Ticks.Any());
        OpenFolderCommand = new Command(() => OpenFolder(_copiedTo), () => _copiedTo != "");
    }

    public RowList<PhotoGroup> Groups { get; } = [];
    /// <summary>Every photo of the last list read, or none while no list belongs to the connected phone.</summary>
    public IReadOnlyList<PhonePhoto> All { get => _all; private set => Set(ref _all, value); }
    /// <summary>The phone the list belongs to, or null while there is no list.</summary>
    internal string? ListOf => _loadedId;
    internal bool IsConnected => _phoneId is not null;
    public ICommand CopyCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand ClearCommand { get; }
    public ICommand TickAllCommand { get; }
    public ICommand OpenFolderCommand { get; }

    /// <summary>Asks for the folder to copy to; null means the user changed their mind. The window shows a dialog here.</summary>
    public Func<string?> ChooseFolder { get; set; } = () => null;
    /// <summary>Where the last photos went.</summary>
    public string LastFolder => _memory.Folder;
    public Action<string> OpenFolder { get; set; } = _ => { };

    /// <summary>True while the page is on screen. Reading the list takes a while, so nothing is read before.</summary>
    public bool IsOpen { get => _isOpen; set { if (Set(ref _isOpen, value) && value) _ = LoadAsync(); } }

    public bool IsReading { get => _isReading; private set { if (Set(ref _isReading, value)) NotifyAll(); } }
    public bool IsCopying { get => _isCopying; private set { if (Set(ref _isCopying, value)) NotifyAll(); } }
    /// <summary>True while songs are sent or changed.</summary>
    public bool IsBusyElsewhere { get => _isBusyElsewhere; set { if (Set(ref _isBusyElsewhere, value)) { NotifyAll(); if (!value && IsOpen) _ = LoadAsync(); } } }
    public bool IsWorking => IsReading || IsCopying;
    public double Progress { get => _progress; private set => Set(ref _progress, value); }
    public string Notice { get => _notice; private set => Set(ref _notice, value); }
    public NoticeKind NoticeKind { get => _noticeKind; private set => Set(ref _noticeKind, value); }

    /// <summary>Also copies the pictures from before the Camera app or the user changed them.</summary>
    public bool KeepOriginals { get => _keepOriginals; set => Set(ref _keepOriginals, value); }

    public bool HasPhotos => Groups.Count > 0;
    public bool HasCopied => _copiedTo != "" && !IsCopying;
    public bool CanChoose => !IsCopying;
    public bool CanRefresh => _phoneId is not null && !IsWorking && !IsBusyElsewhere;
    public bool CanCopy => _phoneId is not null && !IsWorking && !IsBusyElsewhere && Ticks.Any();
    private IEnumerable<PhotoItem> Ticks => Groups.SelectMany(g => g.Photos).Where(p => p.IsTicked);

    public string CopyText => IsCopying ? "Copying" : Ticks.Count() is > 0 and var count ? $"Copy {Items(count)} to PC" : "Copy to PC";
    public string Summary
    {
        get
        {
            if (!HasPhotos) return "";
            List<PhotoItem> ticked = Ticks.ToList();
            return ticked.Count > 0 ? $"{Items(ticked.Count)} selected · about {Messages.Size(ticked.Sum(p => p.Photo.Size))}" : $"{Items(Groups.Sum(g => g.Photos.Count))} on the {Device.Name}";
        }
    }
    public string EmptyText => _phoneId is null ? _disconnected != "" ? _disconnected : "Connect and unlock an iPhone or iPad to see its photos"
        : IsReading ? $"Reading the list of photos. This can take a minute" : _failure != "" ? _failure
        : IsBusyElsewhere ? $"The photos appear when the work on the {Device.Name} is done" : $"No photos on the {Device.Name}";

    private static string Items(int count) => count == 1 ? "1 item" : $"{count:N0} items";

    // ---- Phone ----

    public void Connect(string phoneId)
    {
        if (_phoneId == phoneId) return;
        _phoneId = phoneId;
        if (_loadedId != phoneId) Clear();
        NotifyAll();
        if (IsOpen) _ = LoadAsync();
    }

    public void Disconnect(string reason)
    {
        (_phoneId, _disconnected) = (null, reason);
        Clear();
        // An error stays, because it may say why.
        if (NoticeKind == NoticeKind.Info && !IsCopying) Show(NoticeKind.Info, "");
        NotifyAll();
    }

    public void Rename()
    {
        Notify("");
        foreach (PhotoGroup group in Groups) group.Refresh();
    }

    private void Clear()
    {
        (_loadedId, _failure) = (null, "");
        lock (_waiting) _waiting.Clear();
        _pictures.Clear();
        Selected = null;
        Groups.Replace([]);
        ShowGroups(keep: false);
        All = [];
    }

    /// <summary>Reads the list. True when a new one was read.</summary>
    public async Task<bool> LoadAsync(bool again = false)
    {
        if (_phoneId is not { } id || IsWorking || IsBusyElsewhere || !again && _loadedId == id) return false;
        _failure = "";
        IsReading = true;
        Progress = 0;
        Show(NoticeKind.Info, $"Reading the list of photos from the {Device.Name}. Keep it connected");
        try
        {
            Action<double> report = Throttled<double>(done => Progress = done * 100, () => IsReading);
            await _gate.WaitAsync();
            IReadOnlyList<PhonePhoto> photos;
            try { photos = await Task.Run(() => _memory.Apply(_phone.ReadPhotos(report, default))); }
            finally { _gate.Release(); }
            if (_phoneId != id) return false;
            Fill(photos);
            _loadedId = id;
            All = photos;
            Show(NoticeKind.Info, "");
            return true;
        }
        catch (Exception ex)
        {
            if (!HasPhotos) _failure = Messages.Describe(ex);
            Show(NoticeKind.Error, $"Couldn't read the photos. {Messages.Describe(ex)}");
            return false;
        }
        finally { IsReading = false; }
    }

    private void Fill(IReadOnlyList<PhonePhoto> photos)
    {
        HashSet<string> ticked = Ticks.Select(p => p.Photo.Id).ToHashSet();
        (string, bool)? selected = Selected is { } s ? (s.Name, s.IsSynced) : null;
        // Newest first, as people look for what is recent. The phone's own photos come before the synced ones.
        List<PhotoGroup> groups = photos.GroupBy(p => (Name: PhotoNames.Folder(p), p.IsSynced)).OrderBy(g => g.Key.IsSynced).ThenByDescending(g => g.Key.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new PhotoGroup(g.Key.Name, g.Key.IsSynced, g.OrderByDescending(p => p.Taken).Select(p =>
            {
                var item = new PhotoItem(p, this);
                item.Tick(ticked.Contains(p.Id));
                return item;
            }).ToList(), this)).ToList();
        Groups.Replace(groups);
        Selected = groups.FirstOrDefault(g => (g.Name, g.IsSynced) == selected) ?? groups.FirstOrDefault();
        ShowGroups(keep: false);
        NotifyAll();
    }

    // ---- Choosing ----

    /// <summary>The group clicked last. Its photos are shown even while none of them is ticked.</summary>
    public PhotoGroup? Selected
    {
        get => _selected;
        set
        {
            if (Set(ref _selected, value)) ShowGroups(keep: false);
        }
    }

    /// <summary>How many photos fit side by side. The page sets it from its width.</summary>
    public int Columns { get => _columns; set { if (Set(ref _columns, Math.Max(1, value))) Notify(nameof(Rows)); } }

    /// <summary>
    /// Everything ticked, group by group: the group itself as a heading, then its photos in rows, so that the list only has
    /// to build the rows on screen.
    /// </summary>
    public IReadOnlyList<object> Rows => _shown.SelectMany(g => g.Photos.Chunk(Columns).Select(object (row) => new PhotoRow(row)).Prepend(g)).ToList();

    /// <summary>With <paramref name="keep"/>, a group whose last photo was just unticked stays, so that a wrong click can be taken back.</summary>
    private void ShowGroups(bool keep)
    {
        List<PhotoGroup> shown = Groups.Where(g => g == Selected || g.IsTicked != false || keep && _shown.Contains(g)).ToList();
        if (shown.SequenceEqual(_shown)) return;
        _shown = shown;
        Notify(nameof(Rows));
    }

    internal void Toggle(PhotoGroup group)
    {
        bool value = group.IsTicked != true;
        Tick(group.Photos, value);
        if (value) Selected = group;
    }

    internal void Tick(IReadOnlyList<PhotoItem> photos, bool value)
    {
        if (IsCopying) return;
        foreach (PhotoItem photo in photos) photo.Tick(value);
        ShowGroups(keep: false);
        Ticked();
    }

    internal void Ticked()
    {
        ShowGroups(keep: true);
        foreach (PhotoGroup group in Groups) group.Refresh();
        foreach (string name in new[] { nameof(CopyText), nameof(Summary), nameof(CanCopy) }) Notify(name);
    }

    // ---- Pictures ----

    internal void Ask(PhotoItem photo)
    {
        photo.IsAsked = true;
        lock (_waiting)
        {
            _waiting.Add(photo);
            // Scrolled past long ago. It asks again when it comes back into view.
            if (_waiting.Count > MostWaiting)
            {
                _waiting[0].IsAsked = false;
                _waiting.RemoveAt(0);
            }
        }
        if (!_isFetching) _ = FetchAsync();
    }

    private async Task FetchAsync()
    {
        _isFetching = true;
        try
        {
            // Lets the whole screen ask first.
            await Task.Yield();
            while (true)
            {
                await _gate.WaitAsync();
                try
                {
                    // What came into view last is fetched first.
                    List<PhotoItem> batch;
                    lock (_waiting)
                    {
                        batch = _waiting.TakeLast(PicturesAtOnce).ToList();
                        _waiting.RemoveRange(_waiting.Count - batch.Count, batch.Count);
                    }
                    if (batch.Count == 0) return;
                    Dictionary<string, PhotoItem> items = batch.ToDictionary(p => p.Photo.Id);
                    var pictures = await Task.Run(() =>
                    {
                        var read = new List<(PhotoItem, ImageSource?)>();
                        _phone.ReadThumbnails(batch.Select(p => p.Photo).ToList(), (photo, jpeg) => read.Add((items[photo.Id], Decode(jpeg))));
                        return read;
                    });
                    foreach ((PhotoItem item, ImageSource? picture) in pictures)
                    {
                        if (!item.IsAsked) continue;
                        item.Picture = picture;
                        _pictures.Enqueue(item);
                    }
                    // Pictures of thousands of photos would fill the memory. What is still on screen stays there.
                    while (_pictures.Count > MostPictures) _pictures.Dequeue().Forget();
                }
                finally { _gate.Release(); }
            }
        }
        // The page works without pictures. A lost phone is reported by whoever looks for it.
        catch (Exception ex) when (ex is PhoneException or TimeoutException) { lock (_waiting) _waiting.Clear(); }
        finally { _isFetching = false; }
    }

    private static ImageSource? Decode(byte[]? jpeg)
    {
        if (jpeg is null) return null;
        try
        {
            var picture = new BitmapImage();
            picture.BeginInit();
            picture.CacheOption = BitmapCacheOption.OnLoad;
            picture.DecodePixelWidth = PictureWidth;
            picture.StreamSource = new MemoryStream(jpeg);
            picture.EndInit();
            picture.Freeze();
            return picture;
        }
        // A damaged picture is shown as an empty tile.
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or ArgumentException or IOException or OverflowException or System.Runtime.InteropServices.COMException) { return null; }
    }

    /// <summary>The fingerprints of photos on the phone, or null when the phone can't be read now.</summary>
    internal async Task<IReadOnlyList<byte[]?>?> HashAsync(IReadOnlyList<PhonePhoto> photos, CancellationToken stop)
    {
        if (_phoneId is null || IsCopying || IsBusyElsewhere) return null;
        await _gate.WaitAsync(stop);
        try { return await Task.Run(() => _phone.HashPhotos(photos, stop), stop); }
        catch (Exception ex) when (ex is PhoneException or TimeoutException) { return null; }
        finally { _gate.Release(); }
    }

    // ---- Copying ----

    public void Stop()
    {
        if (_stop is not { IsCancellationRequested: false }) return;
        _stop.Cancel();
        Show(NoticeKind.Info, "Stopping");
        CommandManager.InvalidateRequerySuggested();
    }

    public async Task CopyAsync()
    {
        if (!CanCopy || ChooseFolder() is not { } folder) return;
        // The phone may have been unplugged while the folder was chosen.
        if (!CanCopy) return;
        List<PhonePhoto> photos = Ticks.Select(p => p.Photo).ToList();
        bool keepOriginals = KeepOriginals;
        _copiedTo = "";
        _stop = new CancellationTokenSource();
        CancellationToken stop = _stop.Token;
        IsCopying = true;
        Progress = 0;
        Show(NoticeKind.Info, "Getting ready to copy. Keep the cable plugged in");
        CopyOutcome done;
        await _gate.WaitAsync();
        try
        {
            long total = Math.Max(1, photos.Sum(p => p.Size)), before = 0;
            int at = 0;
            Action<(int Index, long Bytes)> show = Throttled<(int Index, long Bytes)>(p =>
            {
                Progress = 100.0 * p.Bytes / total;
                if (!stop.IsCancellationRequested)
                    Show(NoticeKind.Info, $"Copying {p.Index + 1:N0} of {Items(photos.Count)} · {Messages.Size(p.Bytes)} of about {Messages.Size(total)}. Keep the cable plugged in");
            }, () => IsCopying);
            void Report(int index, long read)
            {
                for (; at < index; at++) before += photos[at].Size;
                show((index, before + Math.Min(read, photos[index].Size)));
            }
            done = await Task.Run(() => _phone.CopyPhotos(photos, folder, keepOriginals, Report, stop));
        }
        catch (Exception ex) { done = new CopyOutcome(0, 0, [], ex); }
        finally
        {
            _gate.Release();
            _stop.Dispose();
            _stop = null;
            IsCopying = false;
        }
        if (done.Copied + done.Skipped > 0) _copiedTo = folder;
        // Also when it was cut off, because the next try has to go to the same place.
        if (_copiedTo != "" && _memory.Folder != folder) _memory.Folder = folder;
        Summarize(done, photos.Count);
        NotifyAll();
        // The phone was not looked for while copying.
        if (done.Error is PhoneException) await _reload();
    }

    private void Summarize(CopyOutcome done, int wanted)
    {
        var parts = new List<string>();
        if (done.Copied > 0 || done.Skipped == 0) parts.Add($"Copied {Items(done.Copied)}");
        if (done.Skipped > 0) parts.Add($"{Items(done.Skipped)} already there");
        if (done.Missing.Count > 0) parts.Add($"{Items(done.Missing.Count)} not stored on the {Device.Name}, maybe only in iCloud");
        string text = string.Join(" · ", parts);
        int left = wanted - done.Copied - done.Skipped - done.Missing.Count;
        if (done.Error is { } error)
            Show(NoticeKind.Error, $"{text}, {left:N0} left. {(error is IOException and not PcFullException or UnauthorizedAccessException ? "Couldn't write to that folder. Check the drive, or choose another folder" : Messages.Describe(error))}");
        else if (left > 0) Show(NoticeKind.Info, $"Stopped. {text}, {left:N0} left. Copy to the same folder again to continue");
        else Show(done.Missing.Count > 0 ? NoticeKind.Info : NoticeKind.Success, text);
    }

    // ---- Texts ----

    /// <summary>Passes a report on to the window at most ten times a second, and only while the work goes on.</summary>
    internal static Action<T> Throttled<T>(Action<T> show, Func<bool> goesOn)
    {
        SynchronizationContext? window = SynchronizationContext.Current;
        var clock = new Stopwatch();
        return value =>
        {
            if (clock.IsRunning && clock.ElapsedMilliseconds < 100) return;
            clock.Restart();
            if (window is null) show(value);
            else window.Post(_ => { if (goesOn()) show(value); }, null);
        };
    }

    private void Show(NoticeKind kind, string text) => (NoticeKind, Notice) = (kind, text);

    private void NotifyAll()
    {
        foreach (string name in new[] { nameof(IsWorking), nameof(HasPhotos), nameof(HasCopied), nameof(CanChoose), nameof(CanRefresh), nameof(CanCopy), nameof(CopyText), nameof(Summary), nameof(EmptyText) }) Notify(name);
        CommandManager.InvalidateRequerySuggested();
    }
}
