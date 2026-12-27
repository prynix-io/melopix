using System.Collections.Concurrent;
using System.IO;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MeloPix.Services;
using QRCoder;

namespace MeloPix;

public enum SendState { New, OnPhone, Sent, Refused }

/// <summary>A photo on this PC that is to go to the phone.</summary>
public sealed class PhotoToSend(string path, PhotoContent content, DateTimeOffset taken) : Observable
{
    private SendState _state;

    public string Path { get; } = path;
    public PhotoContent Content { get; } = content;
    /// <summary>The time of the file. The phone goes by the date inside the photo, where there is one.</summary>
    public DateTimeOffset Taken { get; } = taken;
    /// <summary>The file as it is on this PC, before a date was added.</summary>
    public long FileSize { get; } = new FileInfo(path).Length;
    public string Name { get; } = System.IO.Path.GetFileName(path);
    public string Folder => System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(Path)) ?? "";
    public string Detail => $"{Taken:d MMM yyyy} · {(Content.Length < 1_000_000 ? $"{Math.Max(1, Content.Length / 1000)} KB" : Messages.Size(Content.Length))}";
    public bool IsVideo => PhotoKinds.Type(Name).StartsWith("video", StringComparison.Ordinal);
    public SendState State { get => _state; set { if (Set(ref _state, value)) Notify(nameof(StateText)); } }
    public string StateText => State switch
    {
        SendState.OnPhone => $"Already on the {Device.Name}",
        SendState.Sent => "Saved",
        SendState.Refused => "Could not be saved",
        _ => "",
    };
}

/// <summary>The page that sends photos from this PC. The phone scans a code, opens a page of this program and saves them itself.</summary>
public sealed class SendPhotosViewModel : Observable
{
    private readonly PhotosViewModel _photos;
    private readonly PhotoMemory _memory;
    private readonly string? _certificatePath;
    private readonly Action<string> _log;
    private readonly SemaphoreSlim _checking = new(1, 1);
    private PhotoSender? _sender;
    private List<PhotoToSend> _sending = [];
    private DateTimeOffset _started;
    private bool _isAdding, _isSending, _isWaiting, _isOpened, _skipKnown = true;
    private string _notice = "";
    private NoticeKind _noticeKind;
    private ImageSource? _code;
    private IReadOnlyList<PhoneNetwork> _networks = [];
    private PhoneNetwork? _network;
    private string? _checkedPhone;

    public SendPhotosViewModel(PhotosViewModel photos, PhotoMemory memory, string? certificatePath, Action<string> log)
    {
        (_photos, _memory, _certificatePath, _log) = (photos, memory, certificatePath, log);
        SendCommand = new Command(() => _ = StartAsync(), () => CanSend);
        StopCommand = new Command(Stop, () => IsWorking);
        ClearCommand = new Command(() => { Items.Replace([]); Show(NoticeKind.Info, ""); Refresh(); }, () => CanChange && HasItems);
        RemoveCommand = new RowCommand<PhotoToSend>(item => { Items.Remove(item); Refresh(); }, _ => CanChange);
        photos.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PhotosViewModel.All)) _ = CheckAsync();
            if (e.PropertyName is nameof(PhotosViewModel.All) or nameof(PhotosViewModel.IsReading) or nameof(PhotosViewModel.CanRefresh)) Refresh();
            if (e.PropertyName == nameof(PhotosViewModel.Progress) && IsWaiting) Notify(nameof(Progress));
        };
    }

    public RowList<PhotoToSend> Items { get; } = [];
    public ICommand SendCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand ClearCommand { get; }
    public ICommand RemoveCommand { get; }

    /// <summary>How long the phone gets to write its list after the last photo, before it is read.</summary>
    internal TimeSpan Settle { get; set; } = TimeSpan.FromSeconds(4);

    /// <summary>Tests stay on this PC, so that Windows Firewall has nothing to ask.</summary>
    internal System.Net.IPAddress Listen { get; set; } = System.Net.IPAddress.Any;
    internal Func<IReadOnlyList<PhoneNetwork>> FindNetworks { get; set; } = PhotoSender.Networks;

    public bool IsAdding { get => _isAdding; private set { if (Set(ref _isAdding, value)) Refresh(); } }
    public bool IsSending { get => _isSending; private set { if (Set(ref _isSending, value)) Refresh(); } }
    /// <summary>True from the click on Send until the list of the phone is there to compare with.</summary>
    public bool IsWaiting { get => _isWaiting; private set { if (Set(ref _isWaiting, value)) Refresh(); } }
    public bool IsWorking => IsSending || IsWaiting;
    /// <summary>True once the phone has opened the page.</summary>
    public bool IsOpened { get => _isOpened; private set => Set(ref _isOpened, value); }
    public string Notice { get => _notice; private set => Set(ref _notice, value); }
    public NoticeKind NoticeKind { get => _noticeKind; private set => Set(ref _noticeKind, value); }

    /// <summary>Leaves out photos that are on the phone already, also under another name.</summary>
    public bool SkipKnown { get => _skipKnown; set { if (Set(ref _skipKnown, value)) Refresh(); } }

    public bool HasItems => Items.Count > 0;
    public bool HasKnown => Items.Any(i => i.State == SendState.OnPhone);
    public bool CanChange => !IsWorking && !IsAdding;
    public bool CanSend => CanChange && Waiting.Any();
    /// <summary>Why photos can't be compared with the phone right now.</summary>
    public string CheckText => !SkipKnown || IsWorking ? ""
        : _photos.IsReading ? $"Reading what is on the {Device.Name}"
        : _photos.IsConnected || _photos.ListOf is not null ? "" : "Not compared while the cable is unplugged";
    private IEnumerable<PhotoToSend> Waiting => Items.Where(i => i.State is SendState.New or SendState.Refused || i.State == SendState.OnPhone && !SkipKnown);

    public string SendText => IsSending ? "Sending" : IsWaiting ? "Getting ready" : Waiting.Count() is > 0 and var count ? $"Send {Things(count)} to {Device.Name}" : $"Send to {Device.Name}";
    public string Summary => HasItems ? $"{Things(Items.Count)} · {Messages.Size(Items.Sum(i => i.Content.Length))}" : "";
    public double Progress => IsWaiting ? _photos.Progress : _sending.Count == 0 ? 0 : 100.0 * _sending.Count(i => i.State is SendState.Sent or SendState.Refused) / _sending.Count;

    /// <summary>The code to scan, for the network chosen.</summary>
    public ImageSource? Code { get => _code; private set => Set(ref _code, value); }
    internal string? Address => _sender is not null && Network is not null ? _sender.Address(Network.Address) : null;
    public IReadOnlyList<PhoneNetwork> Networks { get => _networks; private set { if (Set(ref _networks, value)) Notify(nameof(HasNetworks)); } }
    public bool HasNetworks => Networks.Count > 1;
    public PhoneNetwork? Network { get => _network; set { if (Set(ref _network, value)) { Notify(nameof(NetworkHint)); DrawCode(); } } }
    public string NetworkHint => Network is null ? "" : $"The {Device.Name} has to be on the same network as this PC: {Network.Name}";

    private static string Things(int count) => count == 1 ? "1 item" : $"{count:N0} items";
    private void Show(NoticeKind kind, string text) => (NoticeKind, Notice) = (kind, text);

    public void Rename() => Notify("");

    private void Refresh()
    {
        foreach (string name in new[] { nameof(HasItems), nameof(HasKnown), nameof(IsWorking), nameof(CanChange), nameof(CanSend), nameof(SendText), nameof(CheckText), nameof(Summary), nameof(Progress) }) Notify(name);
        CommandManager.InvalidateRequerySuggested();
    }

    // ---- The list ----

    /// <summary>Adds photos and videos, also from inside folders. The same photo under two names is taken once.</summary>
    public async Task AddAsync(IEnumerable<string> paths)
    {
        if (!CanChange) return;
        IsAdding = true;
        Show(NoticeKind.Info, "Looking at the photos");
        try
        {
            List<string> wanted = paths.ToList();
            HashSet<string> have = Items.Select(i => i.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var (found, unreadable, other) = await Task.Run(() => Find(wanted, have));
            List<PhotoToSend> fresh = await WithoutTwinsAsync(found);
            Items.Replace(Items.Concat(fresh));
            var parts = new List<string>();
            if (found.Count > fresh.Count) parts.Add($"{Things(found.Count - fresh.Count)} left out, the same as others in the list");
            if (unreadable > 0) parts.Add($"{Things(unreadable)} can't be read");
            if (fresh.Count == 0 && found.Count == 0 && unreadable == 0) parts.Add(other > 0 ? "No photos or videos found there" : "These are in the list already");
            Show(NoticeKind.Info, string.Join(" · ", parts));
        }
        finally { IsAdding = false; }
        await CheckAsync();
    }

    private static (List<PhotoToSend> Found, int Unreadable, int Other) Find(List<string> paths, HashSet<string> have)
    {
        var all = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        List<string> files = paths.SelectMany<string, string>(p => Directory.Exists(p) ? Directory.EnumerateFiles(p, "*", all).Order(StringComparer.OrdinalIgnoreCase) : [p]).ToList();
        var items = new ConcurrentBag<(int, PhotoToSend)>();
        int unreadable = 0;
        List<string> photos = files.Where(PhotoKinds.Fits).Select(Path.GetFullPath).Where(have.Add).ToList();
        Parallel.ForEach(photos.Index(), new ParallelOptions { MaxDegreeOfParallelism = 4 }, file =>
        {
            try
            {
                var taken = new DateTimeOffset(File.GetLastWriteTime(file.Item));
                items.Add((file.Index, new PhotoToSend(file.Item, PhotoDate.Prepare(file.Item, taken), taken)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Interlocked.Increment(ref unreadable); }
        });
        return (items.OrderBy(i => i.Item1).Select(i => i.Item2).ToList(), unreadable, files.Count - photos.Count);
    }

    private async Task<List<PhotoToSend>> WithoutTwinsAsync(List<PhotoToSend> found)
    {
        var twins = new HashSet<PhotoToSend>();
        foreach (var same in Items.Concat(found).GroupBy(i => i.Content.Length).Where(g => g.Count() > 1))
        {
            var seen = new HashSet<string>();
            foreach (PhotoToSend item in same)
                if (await Task.Run(() => item.Content.HashAsync(default)) is { } hash && !seen.Add(Convert.ToHexString(hash))) twins.Add(item);
        }
        return found.Where(i => !twins.Contains(i)).ToList();
    }

    /// <summary>
    /// Marks what is on the phone already. Photos that iTunes put there don't count, because they can't be kept or changed
    /// like one's own. Needs the list of photos, which is read over the cable.
    /// </summary>
    internal async Task CheckAsync()
    {
        await _checking.WaitAsync();
        try
        {
            List<PhonePhoto> phone = _photos.All.Where(p => !p.IsSynced).ToList();
            if (_photos.ListOf is not { } id || IsSending) return;
            // Another phone, or a photo that was deleted there: what was found before may no longer be true.
            foreach (PhotoToSend item in Items)
                if (item.State == SendState.OnPhone || _checkedPhone is not null && _checkedPhone != id) item.State = SendState.New;
            _checkedPhone = id;
            ILookup<long, PhonePhoto> sizes = phone.ToLookup(p => p.Size);
            ILookup<string, PhonePhoto> names = phone.ToLookup(p => Path.GetFileNameWithoutExtension(p.Name), StringComparer.OrdinalIgnoreCase);
            var unsure = new List<(PhotoToSend Item, PhonePhoto Photo)>();
            foreach (PhotoToSend item in Items.Where(i => i.State == SendState.New))
            {
                bool SameTime(PhonePhoto p) => (p.Taken - item.Taken).Duration() <= TimeSpan.FromSeconds(2);
                List<PhonePhoto> equal = sizes[item.Content.Length].Where(p => p.IsVideo == item.IsVideo).ToList();
                // An improved photo is copied to the PC as Photos shows it, so only its name and time agree with the phone's list.
                if (equal.Any(SameTime) || names[Path.GetFileNameWithoutExtension(item.Name)].Any(SameTime)) item.State = SendState.OnPhone;
                else unsure.AddRange(equal.Select(p => (item, p)));
            }
            Refresh();
            if (unsure.Count == 0) return;
            // Two photos can have the same size by chance, so here the contents decide.
            List<PhonePhoto> asked = unsure.Select(u => u.Photo).Distinct().ToList();
            if (await _photos.HashAsync(asked, default) is not { } hashes) return;
            Dictionary<string, byte[]?> known = asked.Zip(hashes).ToDictionary(p => p.First.Id, p => p.Second);
            foreach (var pairs in unsure.GroupBy(u => u.Item))
                if (await Task.Run(() => pairs.Key.Content.HashAsync(default)) is { } mine && pairs.Any(p => known[p.Photo.Id] is { } theirs && theirs.AsSpan().SequenceEqual(mine)))
                    pairs.Key.State = SendState.OnPhone;
            Refresh();
        }
        finally { _checking.Release(); }
    }

    // ---- Sending ----

    public async Task StartAsync()
    {
        if (!CanSend) return;
        if (SkipKnown && (_photos.IsReading || _photos.IsConnected && _photos.ListOf is null))
        {
            // The button works at once, and the wait comes after the click. A gray button looks broken.
            IsWaiting = true;
            Show(NoticeKind.Info, $"Reading what is on the {Device.Name}, to skip photos it has already. The code to scan comes next");
            if (!_photos.IsReading) _ = _photos.LoadAsync();
            while (_photos.IsReading && IsWaiting) await Task.Delay(50);
            if (!IsWaiting) return;
            IsWaiting = false;
            if (_photos.ListOf is null)
            {
                Show(NoticeKind.Error, $"Couldn't read which photos are on the {Device.Name}, so nothing was sent. Try again, or untick the box below to send without comparing");
                return;
            }
        }
        await CheckAsync();
        List<PhotoToSend> items = Waiting.ToList();
        if (items.Count == 0)
        {
            Show(NoticeKind.Success, $"All of these are on the {Device.Name} already");
            return;
        }
        if (!CanSend) return;
        IReadOnlyList<PhoneNetwork> networks = FindNetworks();
        if (networks.Count == 0)
        {
            Show(NoticeKind.Error, $"This PC is not on a network. Connect it to the same Wi-Fi as the {Device.Name}, then try again");
            return;
        }
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        List<OutgoingPhoto> photos = items.Select(i => new OutgoingPhoto(FreeName(i.Name, taken), i.Content, i.Taken)).ToList();
        SynchronizationContext? window = SynchronizationContext.Current;
        PhotoSender sender;
        try { sender = new PhotoSender(photos, await Task.Run(() => PhotoCertificate.Get(_certificatePath, _log)), _log, Listen); }
        catch (Exception ex) when (ex is System.Net.Sockets.SocketException or System.Security.Cryptography.CryptographicException)
        {
            _log(ex.ToString());
            Show(NoticeKind.Error, $"Couldn't open the page for the {Device.Name}: {ex.Message}");
            return;
        }
        foreach (PhotoToSend item in items) item.State = SendState.New;
        (_sender, _sending, _started, IsOpened) = (sender, items, DateTimeOffset.Now, false);
        void OnWindow(Action action)
        {
            void Run() { if (_sender == sender) action(); }
            if (window is null) Run(); else window.Post(_ => Run(), null);
        }
        sender.Opened += () => OnWindow(() =>
        {
            IsOpened = true;
            if (Progress == 0) Show(NoticeKind.Info, $"The {Device.Name} has opened the page. Follow the button there");
        });
        sender.Saved += ids => OnWindow(() => Mark(ids, SendState.Sent));
        sender.Skipped += ids => OnWindow(() => Mark(ids, SendState.Refused));
        KeepAwake.On();
        IsSending = true;
        Networks = networks;
        // Draws the code. The old choice stays where it is still there.
        PhoneNetwork choice = networks.FirstOrDefault(n => n == Network) ?? networks[0];
        _network = null;
        Network = choice;
        Show(NoticeKind.Info, $"Scan the code with the {Device.Name}'s camera");
    }

    private static string FreeName(string name, HashSet<string> taken)
    {
        for (int number = 1; ; number++)
            if (PhotoNames.Numbered(Path.GetFileNameWithoutExtension(name), number) + Path.GetExtension(name) is var free && taken.Add(free)) return free;
    }

    private void DrawCode()
    {
        if (Address is not { } address) { Code = null; return; }
        using var generator = new QRCodeGenerator();
        using QRCodeData data = generator.CreateQrCode(address, QRCodeGenerator.ECCLevel.M);
        using var png = new PngByteQRCode(data);
        var picture = new BitmapImage();
        picture.BeginInit();
        picture.CacheOption = BitmapCacheOption.OnLoad;
        picture.StreamSource = new MemoryStream(png.GetGraphic(10));
        picture.EndInit();
        picture.Freeze();
        Code = picture;
    }

    private void Mark(IReadOnlyList<int> ids, SendState state)
    {
        List<PhotoToSend> items = ids.Select(i => _sending[i]).ToList();
        foreach (PhotoToSend item in items) item.State = state;
        if (state == SendState.Sent) _memory.Add(items.Select(i => new SentPhoto(i.Name, i.Content.Length, i.Taken, DateTimeOffset.Now, i.FileSize)));
        Refresh();
        int saved = _sending.Count(i => i.State == SendState.Sent), left = _sending.Count(i => i.State == SendState.New);
        Show(NoticeKind.Info, $"{saved:N0} of {Things(_sending.Count)} saved on the {Device.Name}");
        if (left == 0) _ = FinishAsync();
    }

    public void Stop()
    {
        if (IsWaiting)
        {
            IsWaiting = false;
            Show(NoticeKind.Info, "Stopped. Nothing was sent");
            return;
        }
        if (!IsSending) return;
        Close();
        int saved = _sending.Count(i => i.State == SendState.Sent);
        Show(NoticeKind.Info, saved == 0 ? "Stopped. Nothing was saved" : $"Stopped. {saved:N0} of {Things(_sending.Count)} saved. Send again for the rest");
    }

    private void Close()
    {
        _sender?.Dispose();
        _sender = null;
        KeepAwake.Off();
        Code = null;
        IsSending = false;
    }

    private async Task FinishAsync()
    {
        int saved = _sending.Count(i => i.State == SendState.Sent), refused = _sending.Count - saved;
        Close();
        string rest = refused > 0 ? $" · {Things(refused)} could not be saved" : "";
        NoticeKind kind = refused > 0 ? NoticeKind.Error : NoticeKind.Success;
        if (saved == 0) { Show(kind, "Nothing was saved" + rest); return; }
        if (!_photos.CanRefresh)
        {
            Show(kind, $"The {Device.Name} saved {Things(saved)}{rest}. Connect the cable to check them");
            return;
        }
        Show(NoticeKind.Info, $"The {Device.Name} saved {Things(saved)}. Checking its Library");
        await Task.Delay(Settle);
        bool read = await _photos.LoadAsync(again: true);
        // Another round was started meanwhile, and has its own things to say.
        if (IsWorking) return;
        int unseen = _memory.Unseen(_started);
        if (!read) Show(kind, $"The {Device.Name} saved {Things(saved)}{rest}. The Library could not be checked");
        else if (unseen > 0) Show(NoticeKind.Error, $"{Things(unseen)} of {saved:N0} not found in the Library of the connected {Device.Name}{rest}. Look in its Photos app before you delete anything here");
        else Show(kind, $"{Things(saved)} saved and found in the Library{rest}");
    }
}
