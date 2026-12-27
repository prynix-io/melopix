
using System.Globalization;
using System.IO;
using System.Windows.Input;
using MeloPix.Services;

namespace MeloPix;

public enum PhoneState { Searching, Ready, Problem }
public enum Page { AddSongs, PhoneSongs, AddPhotos, Photos }
public enum NoticeKind { Info, Success, Error }
/// <summary>What the yellow bar says about names in an old format.</summary>
public enum NameIssue { None, ThaiFixed, ThaiFound, Unreadable }

public sealed class MainViewModel : Observable
{
    private const string VariousArtists = "Various Artists";
    private static readonly StringComparer Natural = StringComparer.Create(CultureInfo.GetCultureInfo("th-TH"), CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);

    private readonly IPhoneClient _phone;
    private readonly SemaphoreSlim _phoneGate = new(1, 1);
    private string? _phoneId;
    private PhoneSnapshot? _snapshot;
    private PhoneState _phoneState;
    private string _phoneTitle = "Looking for an iPhone or iPad", _phoneDetail = "";
    private bool _isSending, _isLoading, _isDragging, _thaiDismissed, _unreadableDismissed, _showsLoading;
    private bool _needsDriver, _needsSetup, _isSettingUp;
    private NameIssue _nameIssue;
    /// <summary>Songs whose Thai names were fixed and that the user has not confirmed yet.</summary>
    private readonly HashSet<SongItem> _thaiFixed = [];
    private string _loadText = "";
    private double _loadProgress;
    private int _bulk;
    private double _progress;
    private string _notice = "", _thaiOffer = "";
    private NoticeKind _noticeKind;
    private string _pattern = TitlePattern.TitleOnly;
    private Page _page;

    public MainViewModel(IPhoneClient phone, IAudio? audio = null, IPhotoClient? photos = null, string? dataFolder = null, Action<string>? log = null)
    {
        _phone = phone;
        RemoveCommand = new Command(Remove, () => Selected.Count > 0 && !IsSending);
        MoveUpCommand = new Command(() => MoveBy(-1), () => CanMove(-1));
        MoveDownCommand = new Command(() => MoveBy(1), () => CanMove(1));
        RestoreCommand = new Command(Restore, () => Editor.CanEdit && !IsSending);
        MergeAlbumCommand = new Command(MergeAlbum, () => Editor.CanEdit && Editor.IsSeveral && !IsSending);
        ClearSentCommand = new Command(ClearSent, () => !IsSending && Songs.Any(s => s.Status == SongStatus.Sent));
        ClearAllCommand = new Command(ClearAll, () => CanChangeList && HasSongs);
        FixThaiCommand = new Command(() => FixThai(Editable().ToList()), () => CanChangeList);
        UndoThaiCommand = new Command(UndoThai, () => CanChangeList);
        ShowUnreadableCommand = new Command(ShowUnreadable, () => CanChangeList);
        DismissThaiCommand = new Command(DismissNames);
        RetryPhoneCommand = new Command(() => { _phoneId = null; _ = RefreshPhoneAsync(retry: true); }, () => !IsBusy);
        SetUpCommand = new Command(() => _ = SetUpAsync(), () => NeedsSetup && !IsBusy);
        SendCommand = new Command(() => _ = SendAsync(), () => CanSend);
        StopCommand = new Command(Stop, () => IsSending && _stop is { IsCancellationRequested: false });
        UndoCommand = new Command(() => StepBack(_undo, _redo, "Undone", "Ctrl+Y does it again"), () => CanUndo);
        RedoCommand = new Command(() => StepBack(_redo, _undo, "Done again", "Ctrl+Z undoes it"), () => CanChangeList && _redo.Count > 0);
        Songs.CollectionChanged += (_, _) => RefreshStatuses();
        Filter = new ListFilter<SongItem>(Songs, ("Title", false, s => s.Title), ("Artist", true, s => s.Artist), ("Album", true, s => s.Album), ("Status", true, s => s.StatusText));
        Filter.Changed += FilterChanged;
        Editor.Batch = Bulk;
        Editor.Editing = field =>
        {
            Checkpoint($"edit {Messages.Songs(Selected.Count)}", (field, Selected));
            if (field == nameof(SongEditor.AlbumHint)) _albumTyped.UnionWith(Selected);
        };
        PhoneSongs = new PhoneSongsViewModel(phone, _phoneGate, () => { _phoneId = null; return RefreshPhoneAsync(retry: true); });
        // The genres of the songs being edited are left out: a half-typed one would be offered back.
        Editor.GenreChoices = () => Genres.Choices(PhoneSongs.PhoneGenres, Songs.Except(Editor.Songs).Select(s => s.Genre));
        log ??= _ => { };
        var memory = new PhotoMemory(dataFolder is null ? null : Path.Combine(dataFolder, "photo-names.json"), log);
        Photos = new PhotosViewModel(photos ?? new ApplePhotoClient(log), _phoneGate, () => { _phoneId = null; return RefreshPhoneAsync(retry: true); }, memory);
        SendPhotos = new SendPhotosViewModel(Photos, memory, dataFolder is null ? null : Path.Combine(dataFolder, "photo-page.pfx"), log);
        Player = new Player(audio ?? new WindowsAudio(), phone, _phoneGate, () => IsBusy);
        Photos.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(PhotosViewModel.IsCopying)) return;
            PhoneSongs.IsBusyElsewhere = Photos.IsCopying;
            if (Photos.IsCopying) Player.LeavePhone();
            Notify(nameof(CanSend));
            CommandManager.InvalidateRequerySuggested();
        };
        PhoneSongs.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(PhoneSongsViewModel.IsSaving)) return;
            Notify(nameof(CanSend));
            Photos.IsBusyElsewhere = PhoneSongs.IsSaving;
            if (PhoneSongs.IsSaving) Player.LeavePhone();
        };
        Songs.CollectionChanged += (_, _) => { if (Player.Song is SongItem song && !Songs.Contains(song)) Player.Stop(); };
        PhoneSongs.Songs.CollectionChanged += (_, _) => { if (Player.Song is PhoneSongItem song && !PhoneSongs.Songs.Contains(song)) Player.Stop(); };
    }

    public PhoneSongsViewModel PhoneSongs { get; }
    public Player Player { get; }
    public PhotosViewModel Photos { get; }
    public SendPhotosViewModel SendPhotos { get; }

    public Page Page
    {
        get => _page;
        set
        {
            if (!Set(ref _page, value)) return;
            foreach (string name in new[] { nameof(IsAddPage), nameof(IsPhonePage), nameof(IsAddPhotosPage), nameof(IsPhotosPage) }) Notify(name);
            // Sending needs the list too, to leave out what is on the phone.
            Photos.IsOpen = IsPhotosPage || IsAddPhotosPage;
        }
    }

    // Bound to the tabs. A tab that is left reports false, which says nothing about where to go.
    public bool IsAddPage { get => Page == Page.AddSongs; set { if (value) Page = Page.AddSongs; } }
    public bool IsPhonePage { get => Page == Page.PhoneSongs; set { if (value) Page = Page.PhoneSongs; } }
    public bool IsAddPhotosPage { get => Page == Page.AddPhotos; set { if (value) Page = Page.AddPhotos; } }
    public bool IsPhotosPage { get => Page == Page.Photos; set { if (value) Page = Page.Photos; } }
    /// <summary>True while the phone is being changed, or photos are copied from it.</summary>
    public bool IsBusy => IsSending || PhoneSongs.IsSaving || _isSettingUp || Photos.IsCopying;

    public RowList<SongItem> Songs { get; } = [];
    public ListFilter<SongItem> Filter { get; }
    public SongEditor Editor { get; } = new();
    public IReadOnlyList<SongItem> Selected => Editor.Songs;

    /// <summary>Raised with the rows that should stay selected after they moved.</summary>
    public event Action<IReadOnlyList<SongItem>>? SelectionWanted;

    public ICommand RemoveCommand { get; }
    public ICommand MoveUpCommand { get; }
    public ICommand MoveDownCommand { get; }
    public ICommand RestoreCommand { get; }
    public ICommand MergeAlbumCommand { get; }
    public ICommand ClearSentCommand { get; }
    public ICommand ClearAllCommand { get; }
    /// <summary>Asks before the whole list is thrown away. The window shows a dialog here.</summary>
    public Func<string, bool> Confirm { get; set; } = _ => false;
    public ICommand FixThaiCommand { get; }
    public ICommand UndoThaiCommand { get; }
    public ICommand ShowUnreadableCommand { get; }
    public ICommand DismissThaiCommand { get; }
    public ICommand RetryPhoneCommand { get; }
    public ICommand SetUpCommand { get; }
    /// <summary>Explains what setting up a phone means and asks. The window shows a dialog here.</summary>
    public Func<bool> ConfirmSetUp { get; set; } = () => false;
    public ICommand SendCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand UndoCommand { get; }
    public ICommand RedoCommand { get; }

    public PhoneState PhoneState { get => _phoneState; private set { if (Set(ref _phoneState, value)) { Notify(nameof(CanSend)); Notify(nameof(SendHint)); } } }
    /// <summary>True when this PC lacks the driver that every program needs to reach an iPhone.</summary>
    public bool NeedsDriver { get => _needsDriver; private set => Set(ref _needsDriver, value); }
    /// <summary>True when the connected phone has never received songs from a computer and can be made ready.</summary>
    public bool NeedsSetup { get => _needsSetup; private set { if (Set(ref _needsSetup, value)) CommandManager.InvalidateRequerySuggested(); } }
    public string PhoneTitle { get => _phoneTitle; private set => Set(ref _phoneTitle, value); }
    public string PhoneDetail { get => _phoneDetail; private set { if (Set(ref _phoneDetail, value)) Notify(nameof(SendHint)); } }
    /// <summary>Says why the Send button is gray when the phone is the reason.</summary>
    public string? SendHint => PhoneState == PhoneState.Problem ? $"Can't send yet. {PhoneDetail}. Your list stays here." : null;

    public bool IsSending
    {
        get => _isSending;
        private set
        {
            if (!Set(ref _isSending, value)) return;
            PhoneSongs.IsBusyElsewhere = Photos.IsBusyElsewhere = value;
            if (value) Player.LeavePhone();
            foreach (string name in new[] { nameof(CanSend), nameof(CanChangeList), nameof(CanUndo), nameof(SendText) }) Notify(name);
            CommandManager.InvalidateRequerySuggested();
        }
    }
    public bool IsLoading { get => _isLoading; private set { if (Set(ref _isLoading, value)) { Notify(nameof(CanSend)); Notify(nameof(CanChangeList)); Notify(nameof(CanUndo)); } } }
    public bool CanChangeList => !IsSending && !IsLoading;
    public bool IsDragging { get => _isDragging; set => Set(ref _isDragging, value); }
    /// <summary>True when reading files takes long enough to be worth showing.</summary>
    public bool ShowsLoading { get => _showsLoading; private set => Set(ref _showsLoading, value); }
    public string LoadText { get => _loadText; private set => Set(ref _loadText, value); }
    /// <summary>Percent of the files read. Zero while still looking for files.</summary>
    public double LoadProgress { get => _loadProgress; private set => Set(ref _loadProgress, value); }

    public double Progress { get => _progress; private set => Set(ref _progress, value); }

    public string Notice { get => _notice; private set => Set(ref _notice, value); }
    public NoticeKind NoticeKind { get => _noticeKind; private set => Set(ref _noticeKind, value); }
    /// <summary>What <see cref="ThaiOffer"/> is about.</summary>
    public NameIssue NameIssue { get => _nameIssue; private set => Set(ref _nameIssue, value); }
    public string ThaiOffer { get => _thaiOffer; private set => Set(ref _thaiOffer, value); }

    public bool HasSongs => Songs.Count > 0;
    private int DuplicateCount => Songs.Count(s => s.Status == SongStatus.Duplicate);
    private int ReadyCount => Songs.Count(s => s.IsShown && IsSendable(s));
    public bool CanSend => CanChangeList && !PhoneSongs.IsSaving && !Photos.IsCopying && PhoneState == PhoneState.Ready && ReadyCount > 0 && TitlePattern.IsValid(Pattern);
    public string SendText => IsSending ? "Sending" : ReadyCount > 0 ? $"Send {(Filter.IsActive ? $"{ReadyCount} shown" : Messages.Songs(ReadyCount))} to {Device.Name}" : $"Send to {Device.Name}";
    public string CountText
    {
        get
        {
            if (!HasSongs) return "";
            if (Filter.IsActive) return $"Showing {Songs.Count(s => s.IsShown)} of {Messages.Songs(Songs.Count)}";
            TimeSpan total = TimeSpan.FromTicks(Songs.Sum(s => s.Info.Duration.Ticks));
            string length = total.TotalHours >= 1 ? $"{(int)total.TotalHours} hr {total.Minutes} min" : total.TotalMinutes >= 1 ? $"{(int)total.TotalMinutes} min" : $"{total.Seconds} sec";
            int twice = DuplicateCount;
            return $"{Messages.Songs(Songs.Count)}{(twice > 0 ? $" · {Messages.Count(twice, "duplicate")}" : "")} · {length}";
        }
    }

    // ---- Title pattern ----

    public IReadOnlyList<string> Patterns => TitlePattern.Suggestions;

    /// <summary>How titles are written on the phone. The list keeps showing the plain title.</summary>
    public string Pattern
    {
        get => _pattern;
        set
        {
            if (!CanChangeList || !Set(ref _pattern, value ?? "")) return;
            Notify(nameof(HasPatternProblem));
            RefreshStatuses();
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public bool HasPatternProblem => !TitlePattern.IsValid(Pattern);

    public string PatternHint
    {
        get
        {
            if (HasPatternProblem) return "The format must include the word Title";
            SongItem? example = Selected.FirstOrDefault() ?? Songs.FirstOrDefault(s => s.IsShown && IsSendable(s)) ?? Songs.FirstOrDefault();
            return example is null ? "Type your own with Artist, Title, Album, Track, Year" : $"On the {Device.Name}:  {TitleOnPhone(example.Info)}";
        }
    }

    private string TitleOnPhone(SongInfo song) => HasPatternProblem ? song.Title : TitlePattern.Apply(Pattern, song);

    // ---- Phone ----

    /// <summary>Called on a timer. Looks for a phone and reads it when it is new.</summary>
    public async Task RefreshPhoneAsync(bool retry = false)
    {
        if (IsBusy || !await _phoneGate.WaitAsync(retry ? Timeout.Infinite : 0)) return;
        string? found = null;
        try
        {
            string id = await Task.Run(_phone.FindPhone);
            if (id == _phoneId) return;
            found = id;
            _phoneId = id;
            _snapshot = null;
            NeedsSetup = false;
            PhoneState = PhoneState.Searching;
            PhoneTitle = $"Reading the {Device.Name}";
            PhoneDetail = "";
            ShowPhone(await Task.Run(_phone.Read));
            Photos.Connect(id);
        }
        catch (Exception ex)
        {
            var problem = (ex as PhoneException)?.Problem;
            Name((ex as PhoneException)?.Device);
            // These clear up by themselves once the user acts on the phone, so keep looking. Others wait for "retry",
            // because reading again every few seconds would not help.
            if (problem is PhoneProblem.NoPhone or PhoneProblem.NotAnswering or PhoneProblem.ManyPhones or PhoneProblem.Locked or PhoneProblem.TrustPending) _phoneId = null;
            _snapshot = null;
            PhoneState = PhoneState.Problem;
            PhoneTitle = problem switch
            {
                PhoneProblem.NoPhone => "No iPhone or iPad connected",
                PhoneProblem.NotAnswering => "Plugged in, but not answering",
                PhoneProblem.NoDriver => "Apple's driver is missing",
                PhoneProblem.NeverSynced => $"This {Device.Name} needs a one-time setup",
                PhoneProblem.NoMusicLibrary => $"This {Device.Name} isn't ready yet",
                _ => $"This {Device.Name} can't be used",
            };
            NeedsDriver = problem == PhoneProblem.NoDriver;
            NeedsSetup = problem == PhoneProblem.NeverSynced;
            PhoneDetail = Messages.Describe(ex);
            PhoneSongs.Disconnect(PhoneDetail);
            // Photos need no music library, so a phone that can't take songs yet can still show them.
            if (found is not null && problem is PhoneProblem.NeverSynced or PhoneProblem.NoMusicLibrary or PhoneProblem.UnclearLibrary) Photos.Connect(found!);
            else Photos.Disconnect(PhoneDetail);
            RefreshStatuses();
        }
        finally { _phoneGate.Release(); }
    }

    private async Task SetUpAsync()
    {
        if (!NeedsSetup || IsBusy || !ConfirmSetUp()) return;
        // The phone may have been unplugged or swapped while the question was open.
        if (!NeedsSetup || IsBusy) return;
        _isSettingUp = PhoneSongs.IsBusyElsewhere = Photos.IsBusyElsewhere = true;
        Exception? error = null;
        await _phoneGate.WaitAsync();
        try
        {
            NeedsSetup = false;
            PhoneState = PhoneState.Searching;
            PhoneTitle = $"Setting up the {Device.Name}";
            PhoneDetail = "Keep the cable plugged in. This takes a few seconds";
            await Task.Run(_phone.Prepare);
        }
        catch (Exception ex) { error = ex; }
        finally
        {
            _isSettingUp = PhoneSongs.IsBusyElsewhere = Photos.IsBusyElsewhere = false;
            _phoneGate.Release();
        }
        _phoneId = null;
        await RefreshPhoneAsync(retry: true);
        // What the phone shows now decides, not how the setup ended.
        if (PhoneState == PhoneState.Ready) Show(NoticeKind.Success, $"The {Device.Name} is ready. You can send songs now");
        else if (error is not null) PhoneDetail = $"The setup didn't finish. {Messages.Describe(error)}";
        CommandManager.InvalidateRequerySuggested();
    }

    // Buttons and messages call the device what it is.
    private void Name(string? device)
    {
        if (!Device.Current.Is(device)) return;
        PhoneSongs.Rename();
        Photos.Rename();
        SendPhotos.Rename();
        Notify("");
    }

    private void ShowPhone(PhoneSnapshot snapshot)
    {
        Name(snapshot.Device);
        _snapshot = snapshot;
        NeedsDriver = NeedsSetup = false;
        PhoneState = PhoneState.Ready;
        PhoneTitle = snapshot.Name;
        PhoneDetail = $"iOS {snapshot.IosVersion} · {Messages.Size(snapshot.FreeBytes)} free · {Messages.Songs(snapshot.Songs.Count)}";
        PhoneSongs.Load(_phoneId ?? "", snapshot.Songs);
        RenumberAutomatic();
        RefreshStatuses();
    }

    // ---- List ----

    public async Task AddAsync(IEnumerable<string> paths)
    {
        if (!CanChangeList) return;
        Page = Page.AddSongs;
        IsLoading = true;
        Show(NoticeKind.Info, "Reading the files");
        try
        {
            var present = Songs.Select(s => s.Info.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            string[] dropped = paths.ToArray();
            (List<SongInfo> added, List<string> broken, List<string> other) = await Watch(count => ReadAll(dropped, present, count));
            IReadOnlyList<SongItem> selected = Selected;
            int twice = DuplicateCount;
            if (added.Count > 0) Checkpoint($"add {Messages.Songs(added.Count)}");
            Bulk(() =>
            {
                List<SongItem> items = added.Select(info => new SongItem(info)).ToList();
                foreach (SongItem item in items) item.RepairThai();
                // When most old names in a folder are clearly Thai, the unclear ones are too.
                List<SongItem> unclear = items.Where(s => s.IsUnreadable).ToList();
                if (items.Count(s => s.ThaiFix is not null) > unclear.Count * 2) foreach (SongItem item in unclear) item.RepairThai(amongThai: true);
                _thaiFixed.UnionWith(items.Where(s => s.ThaiFix is not null));
                foreach (SongItem item in items) { item.Editing += SongEditing; item.Edited += SongEdited; }
                Songs.Replace(Songs.Concat(items));
                NumberWhereNeeded();
            });
            // Otherwise the new songs could be hidden, as if nothing had been added.
            if (added.Count > 0 && Filter.IsActive) Filter.Clear();
            if (added.Count > 0) SelectionWanted?.Invoke(selected);
            _thaiDismissed = _unreadableDismissed = false;
            RefreshThaiOffer();

            var parts = new List<string>();
            if (added.Count > 0) parts.Add($"Added {Messages.Songs(added.Count)}");
            twice = DuplicateCount - twice;
            if (twice > 0) parts.Add($"{Messages.Count(twice, "duplicate")} won't be sent");
            if (broken.Count > 0) parts.Add($"Couldn't open {Messages.Count(broken.Count, "file")}: {string.Join(", ", broken.Take(3))}{(broken.Count > 3 ? " and more" : "")}");
            if (added.Count(s => s.HadLostText) is > 0 and int lost)
                parts.Add($"{Messages.Songs(lost)} had names saved as \"????\", so the file name was used instead");
            if (other.Count > 0)
            {
                List<string> kinds = other.Select(f => Path.GetExtension(f).ToLowerInvariant()).Where(k => k != "").Distinct().Order().ToList();
                parts.Add($"Skipped {Messages.Count(other.Count, "file")} that {(other.Count == 1 ? "is" : "are")} not MP3"
                    + (kinds.Count > 0 ? $" ({string.Join(", ", kinds.Take(4))}{(kinds.Count > 4 ? " and more" : "")})" : ""));
            }
            if (parts.Count == 0) parts.Add("Nothing new to add. The files are already in the list, or the folder has no MP3s");
            Show(broken.Count > 0 ? NoticeKind.Error : NoticeKind.Info, string.Join(" · ", parts));
        }
        finally
        {
            IsLoading = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    // One processor is left for the window, so it keeps responding.
    private static ParallelQuery<T> InParallel<T>(IEnumerable<T> items) =>
        items.AsParallel().AsOrdered().WithDegreeOfParallelism(Math.Clamp(Environment.ProcessorCount - 1, 1, 16));

    /// <summary>How far reading has come. Written by the readers, looked at by the window.</summary>
    private sealed class ReadCount
    {
        private int _done;
        public volatile int Found, Total;
        public int Done => Volatile.Read(ref _done);
        public void Add() => Interlocked.Increment(ref _done);
    }

    /// <summary>Runs work in the background and shows how far it is. Looking at the count, instead of being told, cannot arrive late.</summary>
    private async Task<T> Watch<T>(Func<ReadCount, T> work)
    {
        var count = new ReadCount();
        Task<T> task = Task.Run(() => work(count));
        try
        {
            while (await Task.WhenAny(task, Task.Delay(120)) != task)
            {
                LoadProgress = count.Total == 0 ? 0 : 100.0 * count.Done / count.Total;
                LoadText = count.Total > 0 ? $"Reading {count.Done} of {Messages.Count(count.Total, "file")}"
                    : count.Found > 0 ? $"Looking for MP3 files. Found {count.Found} so far" : "Looking for MP3 files";
                ShowsLoading = true;
            }
            return await task;
        }
        finally
        {
            ShowsLoading = false;
            LoadText = "";
            LoadProgress = 0;
        }
    }

    // ---- Language of old names ----

    public IReadOnlyList<TextLanguage> Languages => TextLanguage.All;
    public bool CanChooseLanguage => Editor.CanEdit && Selected.Any(s => s.Info.HasOldText);

    /// <summary>The language of the selected songs' old names, or null when they differ.</summary>
    public TextLanguage? Language
    {
        get => Selected.Where(s => s.Info.HasOldText).Select(s => s.Language).Distinct().ToList() is [{ } one] ? one : null;
        set { if (value is not null && value != Language) _ = ReadAsAsync(value); }
    }

    public async Task ReadAsAsync(TextLanguage language)
    {
        List<SongItem> songs = Selected.Where(s => s.Info.HasOldText && s.CanEdit).ToList();
        if (!CanChangeList || songs.Count == 0) return;
        IsLoading = true;
        try
        {
            List<SongInfo?> read = await Watch(count =>
            {
                count.Total = songs.Count;
                return InParallel(songs.Select(s => s.Info.Path).ToList()).Select(path =>
                {
                    try { return TagService.Read(path, language); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
                    finally { count.Add(); }
                }).ToList();
            });
            if (read.Any(r => r is not null)) Checkpoint($"change the language of {Messages.Songs(songs.Count)}");
            Bulk(() =>
            {
                foreach ((SongItem song, SongInfo? info) in songs.Zip(read)) if (info is not null) song.ReadAgain(info, language);
                NumberWhereNeeded();
            });
            RefreshThaiOffer();
            int missing = read.Count(r => r is null);
            Show(missing > 0 ? NoticeKind.Error : NoticeKind.Info, missing > 0
                ? $"Couldn't read {Messages.Count(missing, "file")} again. They may have been moved or deleted"
                : language == TextLanguage.AsStored ? $"Names of {Messages.Songs(songs.Count)} are shown as stored"
                : $"Read names of {Messages.Songs(songs.Count)} as {language}. If they look wrong, choose another language");
        }
        finally
        {
            IsLoading = false;
            Editor.Refresh();
            NotifySelection();
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private void NotifySelection()
    {
        foreach (string name in new[] { nameof(PatternHint), nameof(CanChooseLanguage), nameof(Language) }) Notify(name);
    }

    // In a folder, only these are worth mentioning. Nobody expects a cover picture to be sent.
    private static readonly HashSet<string> OtherMusic = new(StringComparer.OrdinalIgnoreCase)
        { ".m4a", ".m4b", ".m4p", ".mp4", ".aac", ".wav", ".flac", ".wma", ".ogg", ".oga", ".opus", ".aif", ".aiff", ".ape", ".alac" };

    private static (List<SongInfo> Added, List<string> Broken, List<string> Other) ReadAll(string[] paths, HashSet<string> present, ReadCount count)
    {
        var files = new List<string>();
        var other = new List<string>();
        static bool IsMp3(string path) => Path.GetExtension(path).Equals(".mp3", StringComparison.OrdinalIgnoreCase);
        foreach (string path in paths)
        {
            if (Directory.Exists(path))
                foreach (string file in Directory.EnumerateFiles(path, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
                {
                    if (IsMp3(file)) files.Add(file);
                    else if (OtherMusic.Contains(Path.GetExtension(file))) other.Add(file);
                    count.Found = files.Count;
                }
            else if (IsMp3(path)) files.Add(path);
            else other.Add(path);
        }
        List<string> fresh = files.Where(present.Add).ToList();
        count.Total = fresh.Count;
        var results = InParallel(fresh).Select(path =>
        {
            try { return (Path: path, Song: TagService.Read(path)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return (Path: path, Song: (SongInfo?)null); }
            finally { count.Add(); }
        }).ToList();
        // Explorer hands files over in no useful order. Album order, then file name, is what people expect to see.
        List<SongInfo> added = results.Where(r => r.Song is not null).Select(r => r.Song!)
            .OrderBy(s => Path.GetDirectoryName(s.Path), Natural).ThenBy(s => (ThaiText.Repair(s) ?? s).Album, Natural)
            .ThenBy(s => s.Disc).ThenBy(s => s.Track == 0 ? int.MaxValue : s.Track).ThenBy(s => Path.GetFileName(s.Path), Natural).ToList();
        return (added, results.Where(r => r.Song is null).Select(r => Path.GetFileName(r.Path)).ToList(), other);
    }

    public void SetSelection(IEnumerable<SongItem> songs)
    {
        // Keep table order: merging and moving depend on it.
        HashSet<SongItem> chosen = songs.ToHashSet();
        Editor.Songs = Songs.Where(chosen.Contains).ToList();
        NotifySelection();
    }

    private void Remove()
    {
        HashSet<SongItem> gone = Selected.ToHashSet();
        List<SongItem> shown = Songs.Where(s => s.IsShown).ToList();
        int first = shown.FindIndex(gone.Contains);
        SongItem? next = shown.Skip(first).FirstOrDefault(s => !gone.Contains(s)) ?? shown.LastOrDefault(s => !gone.Contains(s));
        Checkpoint($"remove {Messages.Songs(gone.Count)}");
        Songs.Replace(Songs.Where(s => !gone.Contains(s)));
        RefreshThaiOffer();
        Show(NoticeKind.Info, $"Removed {Messages.Songs(gone.Count)} from the list. Ctrl+Z brings {(gone.Count == 1 ? "it" : "them")} back");
        SelectionWanted?.Invoke(next is null ? [] : [next]);
    }

    private void ClearAll()
    {
        int hidden = Songs.Count(s => !s.IsShown);
        if (!Confirm($"This removes {(Songs.Count == 1 ? "the song" : $"all {Songs.Count} songs")} from the list"
            + (hidden > 0 ? $", including {Messages.Songs(hidden)} hidden by the filter." : ".")
            + $"\n\nThe files on this PC and the songs on the {Device.Name} stay. Until you send songs or close the program, Ctrl+Z brings the list back.")) return;
        Checkpoint("clear the list");
        Filter.Clear();
        Songs.Replace([]);
        _thaiDismissed = _unreadableDismissed = false;
        RefreshThaiOffer();
        SelectionWanted?.Invoke([]);
        Show(NoticeKind.Info, "Cleared the list. Ctrl+Z brings it back");
    }

    private void ClearSent()
    {
        Checkpoint("clear sent songs");
        Songs.Replace(Songs.Where(s => s.Status != SongStatus.Sent));
        SelectionWanted?.Invoke([]);
        Show(NoticeKind.Info, "");
    }

    private void Restore()
    {
        Checkpoint($"restore {Messages.Songs(Selected.Count)}");
        Bulk(() =>
        {
            foreach (SongItem song in Selected) song.Restore();
            NumberWhereNeeded();
        });
        Editor.Refresh();
    }

    // ---- Order ----

    private bool CanMove(int step) => CanChangeList && Selected.Count > 0
        && Neighbour(step) >= 0;

    private void MoveBy(int step) => MoveTo(Selected, step < 0 ? Neighbour(step) : Neighbour(step) + 1);

    /// <summary>The next row the user can see above or below the selection, or -1.</summary>
    private int Neighbour(int step)
    {
        int at = Songs.IndexOf(step < 0 ? Selected[0] : Selected[^1]) + step;
        while (at >= 0 && at < Songs.Count && !Songs[at].IsShown) at += step;
        return at < Songs.Count ? at : -1;
    }

    /// <summary>Moves songs so that they start before the row now at <paramref name="index"/>.</summary>
    public void MoveTo(IReadOnlyList<SongItem> songs, int index)
    {
        if (!CanChangeList || songs.Count == 0) return;
        HashSet<SongItem> chosen = songs.ToHashSet();
        List<SongItem> moved = Songs.Where(chosen.Contains).ToList();
        SongItem? before = Songs.Skip(index).FirstOrDefault(s => !chosen.Contains(s));
        List<SongItem> order = Songs.Where(s => !chosen.Contains(s)).ToList();
        order.InsertRange(before is null ? order.Count : order.IndexOf(before), moved);
        if (Reorder(order, moved.Select(GroupOf).ToHashSet(), $"move {Messages.Songs(moved.Count)}")) _moved = true;
        SelectionWanted?.Invoke(moved);
    }

    /// <summary>
    /// Puts the rows in order. Albums numbered from the row order follow it. Numbers from the files or typed by the
    /// user stay, so sorting a long list to look something up does not undo the order of its albums.
    /// </summary>
    public void SortBy(string column, bool descending)
    {
        if (!CanChangeList) return;
        List<SongItem> Order<TKey>(Func<SongItem, TKey> key, IComparer<TKey>? comparer = null) =>
            (descending ? Songs.OrderByDescending(key, comparer) : Songs.OrderBy(key, comparer)).ToList();
        IReadOnlyList<SongItem> selected = Selected;
        List<SongItem> order = column switch
        {
            nameof(SongItem.Track) => Order(s => s.Track),
            nameof(SongItem.Artist) => Order(s => s.Artist, Natural),
            nameof(SongItem.Album) => Order(s => s.Album, Natural),
            nameof(SongInfo.Duration) => Order(s => s.Info.Duration),
            nameof(SongItem.Status) => Order(s => s.StatusText, Natural),
            _ => Order(s => s.Title, Natural),
        };
        // Sorted by number, the rows already follow the numbers.
        Reorder(order, column == nameof(SongItem.Track) ? [] : Editable().GroupBy(GroupOf).Where(g => g.All(s => s.AutoNumbered)).Select(g => g.Key).ToHashSet(), "sort the list");
        SelectionWanted?.Invoke(selected);
    }

    private void FilterChanged()
    {
        // Hidden songs must not be edited, moved or removed along with the visible ones.
        SetSelection(Selected.Where(s => s.IsShown).ToList());
        NotifyCounts();
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>True when that changed anything.</summary>
    private bool Reorder(List<SongItem> order, HashSet<(string, string)> groups, string what)
    {
        if (order.SequenceEqual(Songs)) return false;
        Checkpoint(what);
        Dictionary<(string, string), List<SongItem>> before = Editable().GroupBy(GroupOf).ToDictionary(g => g.Key, g => g.ToList());
        Bulk(() =>
        {
            Songs.Replace(order);
            foreach (IGrouping<(string, string), SongItem> group in Editable().GroupBy(GroupOf).Where(g => groups.Contains(g.Key)).ToList())
                if (!group.SequenceEqual(before[group.Key])) Renumber(group);
        });
        Editor.Refresh();
        return true;
    }

    private void MergeAlbum()
    {
        string album = Selected.Select(s => s.Album.Trim()).FirstOrDefault(a => a != "" && a != TagService.UnknownAlbum) ?? "My Songs";
        List<string> artists = Selected.Select(s => s.Info.GroupArtist).Distinct().ToList();
        string artist = artists is [{ Length: > 0 } only] ? only : VariousArtists;
        Checkpoint($"combine {Messages.Songs(Selected.Count)}");
        Bulk(() =>
        {
            foreach (SongItem song in Selected)
            {
                song.Album = album;
                song.AlbumArtist = artist;
            }
            Renumber(Editable().Where(s => GroupOf(s) == GroupOf(Selected[0])));
        });
        Editor.Refresh();
        Show(NoticeKind.Info, $"Combined {Messages.Songs(Selected.Count)} into the album \"{album}\". You can rename it on the right");
    }

    /// <summary>
    /// Numbers albums whose songs lack a number or share one, in row order. Music plays an album by track number, so
    /// otherwise it would fall back to alphabetical order. Called when an edit is finished, not on each keystroke.
    /// </summary>
    public void NumberWhereNeeded()
    {
        _typing = null;
        JoinTypedAlbums();
        Bulk(() =>
        {
            foreach (IGrouping<(string, string), SongItem> album in Editable().GroupBy(GroupOf).ToList())
                if (album.Any(s => s.Track == 0) || album.GroupBy(s => (s.Info.Disc, s.Track)).Any(g => g.Count() > 1))
                    Renumber(album);
        });
        RefreshThaiOffer();
        Editor.Refresh();
    }

    /// <summary>
    /// Music splits an album whose songs have different album artists. Someone who gives songs by several artists one
    /// album name wants one album, so they get a common album artist. Albums named by the files stay as they are.
    /// </summary>
    private void JoinTypedAlbums()
    {
        List<SongItem> typed = _albumTyped.Where(s => s.CanEdit && Songs.Contains(s)).ToList();
        _albumTyped.Clear();
        foreach (string album in typed.Select(s => s.Album.Trim()).Distinct().Where(a => a != "" && a != TagService.UnknownAlbum).ToList())
        {
            List<SongItem> songs = Editable().Where(s => s.Album.Trim() == album && (typed.Contains(s) || s.Album != s.Original.Album)
                // An album artist the user typed is a decision of its own.
                && (s.AlbumArtist.Trim() == "" || s.AlbumArtist == s.Original.AlbumArtist || s.AlbumArtist == VariousArtists)).ToList();
            if (songs.Count == 0 || songs.Select(s => s.Info.GroupArtist).Append(Songs.Any(s => GroupOf(s) == (VariousArtists, album)) ? VariousArtists : songs[0].Info.GroupArtist).Distinct().Count() < 2) continue;
            Checkpoint("make one album");
            Bulk(() => { foreach (SongItem song in songs) song.AlbumArtist = VariousArtists; });
            Show(NoticeKind.Info, $"\"{album}\" has songs by different artists, so its album artist is now \"{VariousArtists}\". Music then shows one album");
        }
    }

    // Once the phone is known, songs added to an album that is already there continue after its last track.
    private void RenumberAutomatic()
    {
        Bulk(() =>
        {
            foreach (IGrouping<(string, string), SongItem> album in Editable().GroupBy(GroupOf).ToList())
                if (album.All(s => s.AutoNumbered)) Renumber(album);
        });
        Editor.Refresh();
    }

    private void Renumber(IEnumerable<SongItem> album)
    {
        List<SongItem> songs = album.ToList();
        if (songs.Count == 0) return;
        (string artist, string name) = GroupOf(songs[0]);
        int number = _snapshot?.Songs
            .Where(s => s.Album == name && (s.AlbumArtist == artist || s.AlbumArtist == "" && s.Artist == artist))
            .Select(s => s.Track).DefaultIfEmpty().Max() ?? 0;
        Bulk(() => { foreach (SongItem song in songs) song.Number(++number); });
    }

    private IEnumerable<SongItem> Editable() => Songs.Where(s => s.CanEdit);
    private static (string Artist, string Album) GroupOf(SongItem song) => (song.Info.GroupArtist, song.Album.Trim());

    // ---- Undo ----

    private sealed record ListState(List<(SongItem Song, SongItem.Memento State)> Rows, IReadOnlyList<SongItem> Selected, PhoneSnapshot? Phone, bool Moved);

    private const int UndoSteps = 50;
    private readonly List<(string What, ListState State)> _undo = [], _redo = [];
    /// <summary>The field being typed in. All its keystrokes are one step.</summary>
    private object? _typing;
    private readonly HashSet<SongItem> _albumTyped = [];
    /// <summary>True when the user put songs in an order of their own.</summary>
    private bool _moved;

    public bool CanUndo => CanChangeList && _undo.Count > 0;
    public bool ShowsUndo => HasSongs || _undo.Count > 0;
    public string UndoHint => _undo.Count > 0 ? $"Undo: {_undo[^1].What} (Ctrl+Z)" : "Undo (Ctrl+Z)";
    /// <summary>True when closing the program would lose work on the list.</summary>
    public bool HasUnsentChanges => Songs.Any(s => s.IsEdited) || _moved && Songs.Any(s => s.CanEdit);

    /// <summary>Remembers the list before a change. Several calls with the same <paramref name="typing"/> make one step.</summary>
    private void Checkpoint(string what, object? typing = null)
    {
        if (typing is not null && typing.Equals(_typing)) return;
        _typing = typing;
        _undo.Add((what, CurrentState()));
        if (_undo.Count > UndoSteps) _undo.RemoveAt(0);
        _redo.Clear();
        NotifyUndo();
    }

    private ListState CurrentState() => new(Songs.Select(s => (s, s.Save())).ToList(), Selected, _snapshot, _moved);

    private void StepBack(List<(string What, ListState State)> from, List<(string What, ListState State)> to, string done, string next)
    {
        (string what, ListState state) = from[^1];
        from.RemoveAt(from.Count - 1);
        to.Add((what, CurrentState()));
        _typing = null;
        _albumTyped.Clear();
        _moved = state.Moved;
        HashSet<SongItem> present = Songs.ToHashSet();
        Bulk(() =>
        {
            foreach ((SongItem song, SongItem.Memento memento) in state.Rows)
            {
                song.Load(memento);
                if (!present.Contains(song)) Filter.Decide(song);
            }
            Songs.Replace(state.Rows.Select(r => r.Song));
        });
        // The numbers may be from before the phone was connected.
        if (state.Phone != _snapshot) RenumberAutomatic();
        if (state.Selected.Any(s => !s.IsShown)) Filter.Clear();
        SetSelection(state.Selected);
        SelectionWanted?.Invoke(state.Selected);
        RefreshThaiOffer();
        Editor.Refresh();
        NotifyUndo();
        Show(NoticeKind.Info, $"{done}: {what}. {next}");
    }

    private void ForgetSteps()
    {
        _undo.Clear();
        _redo.Clear();
        (_typing, _moved) = (null, false);
        NotifyUndo();
    }

    private void NotifyUndo()
    {
        foreach (string name in new[] { nameof(CanUndo), nameof(ShowsUndo), nameof(UndoHint) }) Notify(name);
    }

    // ---- Checks ----

    // Changes made to many songs are remembered by whoever makes them. This is for typing in the table.
    private void SongEditing(SongItem song, SongInfo next)
    {
        if (_bulk > 0) return;
        Checkpoint("edit 1 song");
        if (next.Album != song.Album) _albumTyped.Add(song);
    }

    private void SongEdited() => RefreshStatuses();

    /// <summary>Checks the list once after many changes. Checking after each one takes seconds for a thousand songs.</summary>
    private void Bulk(Action change)
    {
        _bulk++;
        try { change(); }
        finally { _bulk--; }
        RefreshStatuses();
    }

    private static bool IsSendable(SongItem song) => song.Status is SongStatus.Ready or SongStatus.Failed;

    private void RefreshStatuses()
    {
        if (_bulk > 0) return;
        if (!IsSending)
        {
            var onPhone = new DuplicateFinder(_snapshot?.Songs.Where(s => s.IsOnPhone).ToList() ?? []);
            var inList = new DuplicateFinder([]);
            // Otherwise the second copy of a song becomes ready as soon as the first one is sent.
            foreach (SongItem sent in Songs.Where(s => s.Status == SongStatus.Sent)) inList.Add(sent.Info.Title, sent.Info.Artist, sent.Info.Duration);
            foreach (SongItem song in Songs)
            {
                if (song.Status == SongStatus.Sent) continue;
                SongInfo info = song.Info;
                if (info.Title.Trim() == "") song.SetStatus(SongStatus.Invalid, "Enter a title");
                else if (onPhone.Contains(info.Title, info.Artist, info.Duration) || onPhone.Contains(TitleOnPhone(info), info.Artist, info.Duration)) song.SetStatus(SongStatus.Duplicate, $"Already on {Device.Name}");
                else if (inList.Contains(info.Title, info.Artist, info.Duration)) song.SetStatus(SongStatus.Duplicate, "Duplicate in list");
                else
                {
                    if (song.Status != SongStatus.Failed) song.SetStatus(SongStatus.Ready, "Ready");
                    inList.Add(info.Title, info.Artist, info.Duration);
                }
            }
        }
        ColourAlbums();
        NotifyCounts();
    }

    private void NotifyCounts()
    {
        Filter?.NotifyState();
        foreach (string name in new[] { nameof(HasSongs), nameof(ShowsUndo), nameof(CanSend), nameof(SendText), nameof(CountText), nameof(PatternHint) }) Notify(name);
    }

    /// <summary>Gives each album in the list its own colour. A name being typed keeps the colour its album had.</summary>
    private void ColourAlbums()
    {
        HashSet<(string, string)> present = Songs.Select(GroupOf).ToHashSet();
        foreach ((string, string) gone in _colours.Keys.Where(k => !present.Contains(k)).ToList()) _colours.Remove(gone);
        HashSet<int> taken = _colours.Values.ToHashSet();
        int free = 0;
        foreach (SongItem song in Songs)
        {
            if (!_colours.TryGetValue(GroupOf(song), out int colour))
            {
                while (!taken.Add(free)) free++;
                _colours[GroupOf(song)] = colour = free;
            }
            song.AlbumColour = colour % SongItem.AlbumColours;
        }
    }

    private readonly Dictionary<(string, string), int> _colours = [];

    private void RefreshThaiOffer()
    {
        _thaiFixed.IntersectWith(Songs);
        List<(string Before, string After)> examples = Songs.Where(_thaiFixed.Contains).Select(s => s.ThaiFix).OfType<(string, string)>().ToList();
        NameIssue issue = examples.Count > 0 ? NameIssue.ThaiFixed : NameIssue.None;
        if (issue == NameIssue.None && !_thaiDismissed)
        {
            examples = Editable().Select(s => s.ThaiRepairPreview()).OfType<(string, string)>().ToList();
            if (examples.Count > 0) issue = NameIssue.ThaiFound;
        }
        List<SongItem> unreadable = issue != NameIssue.None || _unreadableDismissed ? [] : Songs.Where(s => s.IsUnreadable).ToList();
        if (unreadable.Count > 0) issue = NameIssue.Unreadable;
        NameIssue = issue;
        ThaiOffer = issue switch
        {
            NameIssue.ThaiFixed => $"{(examples.Count == 1 ? "Fixed Thai name:" : $"Fixed Thai names in {examples.Count} songs, e.g.")} \"{examples[0].Before}\" to \"{examples[0].After}\"",
            NameIssue.ThaiFound => $"{Messages.Songs(examples.Count)} still {(examples.Count == 1 ? "has" : "have")} unreadable Thai names. \"Fix all\" would change \"{examples[0].Before}\" to \"{examples[0].After}\"",
            NameIssue.Unreadable => $"{Messages.Songs(unreadable.Count)} {(unreadable.Count == 1 ? "has an unreadable name" : "have unreadable names")}, e.g. \"{unreadable[0].UnreadableName}\". Select {(unreadable.Count == 1 ? "it" : "them")}, then choose the language on the right",
            _ => "",
        };
    }

    private void DismissNames()
    {
        if (NameIssue == NameIssue.Unreadable) _unreadableDismissed = true;
        else _thaiDismissed = true;
        _thaiFixed.Clear();
        RefreshThaiOffer();
    }

    private void ShowUnreadable()
    {
        Filter.Clear();
        SelectionWanted?.Invoke(Songs.Where(s => s.IsUnreadable).ToList());
    }

    private void UndoThai()
    {
        List<SongItem> songs = _thaiFixed.Where(s => s.ThaiFix is not null).ToList();
        Checkpoint("show names as stored");
        Bulk(() =>
        {
            foreach (SongItem song in songs) song.UndoThai();
            NumberWhereNeeded();
        });
        _thaiFixed.Clear();
        _thaiDismissed = false;
        RefreshThaiOffer();
        Editor.Refresh();
        NotifySelection();
        Show(NoticeKind.Info, $"Names of {Messages.Songs(songs.Count)} are back as they are stored in the files");
    }

    private void FixThai(List<SongItem> songs)
    {
        Checkpoint("fix Thai names");
        Bulk(() =>
        {
            foreach (SongItem song in songs.Where(s => s.ThaiRepairPreview() is not null))
            {
                song.RepairThai();
                _thaiFixed.Add(song);
            }
            NumberWhereNeeded();
        });
        RefreshThaiOffer();
        Editor.Refresh();
        NotifySelection();
    }

    private void Show(NoticeKind kind, string text)
    {
        NoticeKind = kind;
        Notice = text;
    }

    // ---- Send ----

    private CancellationTokenSource? _stop;

    public void Stop()
    {
        if (_stop is not { IsCancellationRequested: false }) return;
        _stop.Cancel();
        Show(NoticeKind.Info, "Stopping. Songs already on their way are finished first. Keep the cable plugged in");
        CommandManager.InvalidateRequerySuggested();
    }

    public async Task SendAsync()
    {
        if (!CanSend) return;
        NumberWhereNeeded();
        List<SongItem> batch = Songs.Where(s => s.IsShown && IsSendable(s)).ToList();
        if (batch.Count == 0) return;
        // Setting this first keeps the timer away from the phone; then wait for a read that is still running.
        _stop = new CancellationTokenSource();
        CancellationToken stop = _stop.Token;
        IsSending = true;
        // The phone now has or gets some of these songs, so the list can no longer go back.
        ForgetSteps();
        await _phoneGate.WaitAsync();
        // A late report must not touch songs that are done, also not when the next sending has begun.
        bool isOver = false;
        Lock reporting = new();
        void EndReports() { lock (reporting) isOver = true; }
        try
        {
            Progress = 0;
            foreach (SongItem song in batch)
            {
                // From here on the number is final: if only some songs arrive, the rest must still fit between them.
                song.AutoNumbered = false;
                song.SetStatus(SongStatus.Sending, "Waiting");
            }
            Editor.Refresh();
            if (!stop.IsCancellationRequested) Show(NoticeKind.Info, "Getting ready to send. Keep the cable plugged in");
            var progress = new Progress<TransferProgress>(p =>
            {
                lock (reporting)
                {
                    if (isOver) return;
                    batch[p.Index].SetStatus(SongStatus.Sending, "Sending");
                }
                Progress = p.Fraction * 100;
                Show(NoticeKind.Info, stop.IsCancellationRequested
                    ? $"Stopping. {(p.LeftInGroup > 0 ? $"{Messages.Songs(p.LeftInGroup)} already on {(p.LeftInGroup == 1 ? "its" : "their")} way will be finished" : "Finishing the last song")}. Keep the cable plugged in"
                    : $"Sending \"{batch[p.Index].Title}\" ({p.Index + 1} of {batch.Count}). Keep the cable plugged in");
            });
            List<SongInfo> songs = batch.Select(s => s.Info with { Title = TitleOnPhone(s.Info) }).ToList();
            TransferReport report = await Task.Run(() => new TransferService(_phone).Send(songs, progress, stop));
            EndReports();

            for (int i = 0; i < batch.Count; i++)
                batch[i].SetStatus(report.Songs[i].Result switch
                {
                    SongResult.Sent => SongStatus.Sent,
                    SongResult.Duplicate => SongStatus.Duplicate,
                    SongResult.Stopped => SongStatus.Ready,
                    _ => SongStatus.Failed,
                }, report.Songs[i].Result switch
                {
                    SongResult.Sent => "Sent",
                    SongResult.Duplicate => $"Already on {Device.Name}",
                    SongResult.Stopped => "Ready",
                    _ => "Not sent",
                });
            Summarize(report);
        }
        catch (Exception ex)
        {
            EndReports();
            foreach (SongItem song in batch) song.SetStatus(SongStatus.Failed, "Not sent");
            Show(NoticeKind.Error, Messages.Describe(ex));
        }
        finally
        {
            IsSending = false;
            _stop.Dispose();
            _stop = null;
            _phoneGate.Release();
            RefreshThaiOffer();
            Editor.Refresh();
            CommandManager.InvalidateRequerySuggested();
        }
        // Read the phone again for the new song count and free space.
        _phoneId = null;
        await RefreshPhoneAsync(retry: true);
    }

    private void Summarize(TransferReport report)
    {
        int sent = report.Songs.Count(s => s.Result == SongResult.Sent);
        List<SongOutcome> failed = report.Songs.Where(s => s.Result == SongResult.Failed).ToList();
        if (report.LostSongs.Count > 0)
            Show(NoticeKind.Error, $"Stopped: {Messages.Songs(report.LostSongs.Count)} already on the {Device.Name} went missing, such as \"{report.LostSongs[0].Title}\". Don't send more yet");
        else if (failed.Count > 0)
            Show(NoticeKind.Error, $"Sent {Messages.Songs(sent)}, {failed.Count} failed: {Messages.Describe(failed[0].Error!)}");
        else if (report.Songs.Count(s => s.Result == SongResult.Stopped) is > 0 and int left)
            Show(NoticeKind.Info, $"Stopped. Sent {Messages.Songs(sent)}, {left} not sent yet. Click Send to continue");
        else
            Show(NoticeKind.Success, $"Sent {Messages.Songs(sent)} and confirmed on the {Device.Name}. Open Music to listen");
    }
}
