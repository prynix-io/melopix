using System.Globalization;
using System.Windows.Input;
using MeloPix.Services;

namespace MeloPix;

/// <summary>The page with the songs already on the phone. Nothing reaches the phone before <see cref="SaveAsync"/> or <see cref="DeleteAsync"/>.</summary>
public sealed class PhoneSongsViewModel : Observable
{
    private const int SecondsPerSong = 6;
    private static readonly StringComparer Natural = StringComparer.Create(CultureInfo.GetCultureInfo("th-TH"), CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);

    private readonly IPhoneClient _phone;
    private readonly SemaphoreSlim _gate;
    private readonly Func<Task> _reload;
    private CancellationTokenSource? _stop;
    private bool _isConnected, _isSaving, _isDeleting, _isRefreshing, _canStop, _isBusyElsewhere, _bulk, _refreshFailed;
    private string _disconnected = "", _phoneId = "";
    /// <summary>Songs with unsaved changes from phones that are not connected now, by phone.</summary>
    private readonly Dictionary<string, List<PhoneSongItem>> _kept = [];
    private double _progress;
    private string _notice = "";
    private NoticeKind _noticeKind;

    public PhoneSongsViewModel(IPhoneClient phone, SemaphoreSlim gate, Func<Task> reload)
    {
        (_phone, _gate, _reload) = (phone, gate, reload);
        SaveCommand = new Command(() => _ = SaveAsync(), () => CanSave);
        DeleteCommand = new Command(() => _ = DeleteAsync(), () => CanDelete);
        StopCommand = new Command(Stop, () => IsSaving && _stop is { IsCancellationRequested: false });
        RestoreCommand = new Command(Restore, () => Editor.CanEdit && Editor.Songs.Any(s => s.HasChanges));
        Editor.GenreChoices = () => Genres.Choices(PhoneGenres, Songs.Except(Editor.Songs).Select(s => s.Genre));
        FillCommand = new Command(Fill, () => !IsSaving && CanFill);
        RefreshCommand = new Command(() => _ = RefreshAsync(), () => CanRefresh);
        Filter = new ListFilter<PhoneSongItem>(Songs, ("Title", false, s => s.Title), ("Artist", true, s => s.Artist), ("Album", true, s => s.Album),
            ("Status", true, s => s.StateText));
        Filter.Changed += () =>
        {
            SetSelection(Editor.Songs.Where(s => s.IsShown).ToList());
            NotifyCounts();
            CommandManager.InvalidateRequerySuggested();
        };
        Editor.Batch = change =>
        {
            _bulk = true;
            try { change(); }
            finally { _bulk = false; }
            Refresh();
        };
    }

    public RowList<PhoneSongItem> Songs { get; } = [];
    public ListFilter<PhoneSongItem> Filter { get; }
    public PhoneSongEditor Editor { get; } = new();
    public ICommand SaveCommand { get; }
    public ICommand DeleteCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand RestoreCommand { get; }
    public ICommand FillCommand { get; }
    public ICommand RefreshCommand { get; }

    /// <summary>Asks before the phone is changed. The window shows a dialog here.</summary>
    public Func<string, bool> Confirm { get; set; } = _ => false;

    /// <summary>Asks before songs are deleted, with a heading and the details.</summary>
    public Func<string, string, bool> ConfirmDelete { get; set; } = (_, _) => false;

    /// <summary>Tells the user something, with a heading and the details.</summary>
    public Action<string, string> Tell { get; set; } = (_, _) => { };

    /// <summary>True while names are saved or songs are deleted.</summary>
    public bool IsSaving
    {
        get => _isSaving;
        private set
        {
            if (!Set(ref _isSaving, value)) return;
            Editor.IsLocked = value;
            NotifyCounts();
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>Deleting a few songs is one step that can't be cut short.</summary>
    public bool CanStop { get => _canStop; private set => Set(ref _canStop, value); }

    /// <summary>True while new songs are being sent.</summary>
    public bool IsBusyElsewhere { get => _isBusyElsewhere; set { _isBusyElsewhere = value; NotifyCounts(); } }

    public double Progress { get => _progress; private set => Set(ref _progress, value); }
    public string Notice { get => _notice; private set => Set(ref _notice, value); }
    public NoticeKind NoticeKind { get => _noticeKind; private set => Set(ref _noticeKind, value); }

    private int KeptCount => _kept.Values.Sum(songs => songs.Count);
    /// <summary>Includes changes to a phone that was unplugged.</summary>
    public int UnsavedCount => Songs.Count(s => s.HasChanges) + KeptCount;
    public bool HasSongs => Songs.Count > 0;
    private int ReadyCount => Songs.Count(s => s.IsShown && s.WillSave);
    public bool CanSave => _isConnected && !IsSaving && !IsBusyElsewhere && ReadyCount > 0;
    public bool CanDelete => _isConnected && !IsSaving && !IsBusyElsewhere && Editor.HasSongs;
    public string StopText => _isDeleting ? "Stop deleting" : "Stop after this song";
    public string SaveText => _isDeleting ? "Deleting" : IsSaving ? "Saving" : ReadyCount > 0 ? $"Save {(Filter.IsActive ? $"{ReadyCount} shown" : Messages.Songs(ReadyCount))} to {Device.Name}" : $"Save to {Device.Name}";
    public bool CanRefresh => !IsSaving && !IsBusyElsewhere && !_isRefreshing;
    public string RefreshText => _isRefreshing ? "Refreshing" : "Refresh";

    /// <summary>The tick in the table's header: every shown song is selected, some are (null), or none.</summary>
    public bool? IsAllSelected => Editor.Songs.Count == 0 ? false : Editor.Songs.Count >= Songs.Count(s => s.IsShown) ? true : null;

    // The selected songs, or all of them when none of the selected ones needs it.
    private List<PhoneSongItem> Fillable
    {
        get
        {
            List<PhoneSongItem> selected = Editor.Songs.Where(s => s.CanFill).ToList();
            return selected.Count > 0 ? selected : Songs.Where(s => s.IsShown && s.CanFill).ToList();
        }
    }
    public bool CanFill => Songs.Any(s => s.IsShown && s.CanFill);
    public string FillText => $"Fill in artist for {(Editor.Songs.Any(s => s.CanFill) ? $"{Fillable.Count} selected" : Messages.Songs(Fillable.Count))}";
    /// <summary>True when changes are waiting only because no phone can be reached.</summary>
    public bool IsWaiting => !_isConnected && KeptCount > 0;
    public string SaveHint => IsWaiting ? $"Your changes to {Messages.Songs(KeptCount)} are kept. They come back when you connect the same {Device.Name}."
        : !_isConnected ? ""
        : Songs.Any(s => s.IsShown && s.WillSave) ? $"Save writes every song marked \"Not saved yet\" or \"Check artist\" to the {Device.Name}."
        : $"The table shows what is on the {Device.Name}. Changes stay here until you click Save.";
    public string EmptyText => _isConnected ? $"No songs on the {Device.Name} yet" : _disconnected != "" ? _disconnected : "Connect and unlock an iPhone or iPad to see its songs";
    public string Summary
    {
        get
        {
            if (Filter.IsActive) return $"Showing {Songs.Count(s => s.IsShown)} of {Messages.Songs(Songs.Count)}. Only shown songs are saved";
            int blank = Songs.Count(s => s.LacksArtist && s.Stored.IsSynced), unsaved = Songs.Count(s => s.HasChanges);
            var parts = new List<string>();
            if (blank > 0) parts.Add($"{Messages.Songs(blank)} without an artist on the {Device.Name}");
            if (unsaved > 0) parts.Add($"{unsaved} not saved yet");
            return parts.Count > 0 ? string.Join(" \u00b7 ", parts) : HasSongs ? "Tick songs to edit or delete them, or double-click a name to change it" : "";
        }
    }

    // ---- List ----

    /// <summary>Shows what the phone holds. Unsaved edits stay when the same song comes back unchanged.</summary>
    public void Load(string phoneId, IReadOnlyList<PhoneSong> songs)
    {
        if (phoneId != _phoneId) Clear();
        (_isConnected, _phoneId) = (true, phoneId);
        if (_refreshFailed) Show(NoticeKind.Info, "");
        _refreshFailed = false;
        var guesser = new ArtistGuesser(songs);
        Dictionary<long, PhoneSongItem> before = Songs.Concat(_kept.GetValueOrDefault(phoneId, [])).ToDictionary(s => s.Stored.Id);
        _kept.Remove(phoneId);
        var items = new List<PhoneSongItem>();
        foreach (PhoneSong song in songs)
        {
            ArtistGuess? guess = song.IsSynced ? guesser.Guess(song.Title) : null;
            if (before.TryGetValue(song.Id, out PhoneSongItem? item) && item.Stored.HasSameNames(song)) item.Update(song, guess);
            else
            {
                item = new PhoneSongItem(song, guess);
                item.Edited += Changed;
            }
            items.Add(item);
        }
        foreach (PhoneSongItem gone in before.Values.Except(items)) gone.Edited -= Changed;
        Judge(items);
        // New songs come first, and what needs a look before the rest. Known songs keep their rows, so ticked ones never jump out of sight.
        var rows = Songs.Select((s, i) => (s, i)).ToDictionary(r => r.s, r => r.i);
        List<PhoneSongItem> order = items.OrderBy(s => rows.GetValueOrDefault(s, -1)).ThenBy(s => s.State switch { EditState.Unchanged => 2, EditState.FromApple => 3, EditState.NoArtist => 1, _ => 0 })
            .ThenBy(s => s.Title, Natural).ToList();
        // Songs already in the table stay where they are, so a refresh does not hide what is being edited.
        foreach (PhoneSongItem item in order.Where(i => !before.ContainsValue(i))) Filter.Decide(item);
        Songs.Replace(order);
        Editor.Refresh();
        NotifyCounts();
    }

    /// <summary>Empties the table: without a phone, it would show songs that may no longer be there.</summary>
    public void Disconnect(string reason)
    {
        // Results are about the phone that is gone. An error stays, because it may say why.
        if (_isConnected && NoticeKind != NoticeKind.Error && !_isRefreshing) Show(NoticeKind.Info, "");
        (_isConnected, _disconnected) = (false, reason);
        Clear();
        NotifyCounts();
    }

    // Unsaved changes wait for their own phone to come back.
    private void Clear()
    {
        if (!HasSongs) return;
        List<PhoneSongItem> changed = Songs.Where(s => s.HasChanges).ToList();
        if (changed.Count > 0) _kept[_phoneId] = changed;
        foreach (PhoneSongItem gone in Songs.Except(changed)) gone.Edited -= Changed;
        Songs.Replace([]);
        SetSelection([]);
    }

    /// <summary>Every genre on the phone, as it is spelled there.</summary>
    public IEnumerable<string> PhoneGenres => Songs.Select(s => s.Stored.Genre);

    public IReadOnlyList<StatusHelp> Statuses => StatusHelp.All;

    /// <summary>Another kind of device was connected, so every text that names it changes.</summary>
    public void Rename()
    {
        if (!IsSaving && !_isRefreshing) Show(NoticeKind.Info, "");
        Notify("");
        Editor.Refresh();
        Judge(Songs);
    }

    public void SetSelection(IEnumerable<PhoneSongItem> songs)
    {
        Editor.Songs = songs.ToList();
        Notify(nameof(IsAllSelected));
        Notify(nameof(FillText));
    }

    private void Changed()
    {
        // The last result is old news once something else was changed.
        if (!IsSaving) Show(NoticeKind.Info, "");
        Refresh();
    }

    private void Refresh()
    {
        if (IsSaving || _bulk) return;
        Judge(Songs);
        NotifyCounts();
    }

    private static void Judge(IReadOnlyList<PhoneSongItem> songs)
    {
        // Two spellings of one name would rename it for every song that has it, so all songs must agree.
        List<string> artists = songs.Select(s => s.Stored.Artist).Distinct().ToList(), albumArtists = songs.Select(s => s.Stored.AlbumArtist).Distinct().ToList(),
            genres = songs.Select(s => s.Stored.Genre).Distinct().ToList();
        List<(string Artist, string Album)> albums = songs.Select(s => (s.Stored.AlbumArtist, s.Stored.Album)).Distinct().ToList();
        foreach (PhoneSongItem song in songs)
        {
            string? other = null;
            SongEdit change = song.Change;
            if (change.Group is { } group && song.Missing is null)
            {
                other = song.Stored.Artist == group.Artist ? null : PhoneNames.OtherSpelling(group.Artist, artists);
                other ??= song.Stored.AlbumArtist == group.AlbumArtist ? null : PhoneNames.OtherSpelling(group.AlbumArtist, albumArtists);
                other ??= PhoneNames.OtherSpelling(group.Album, albums.Where(a => a.Artist == group.AlbumArtist).Select(a => a.Album));
                if (other is null) { artists.Add(group.Artist); albumArtists.Add(group.AlbumArtist); albums.Add((group.AlbumArtist, group.Album)); }
            }
            if (other is null && change.Genre is { } genre && song.Missing is null)
            {
                other = PhoneNames.OtherSpelling(genre, genres);
                if (other is null) genres.Add(genre);
            }
            song.Judge(other is null ? null : $"Spell as {other}");
        }
    }

    private void Fill()
    {
        List<PhoneSongItem> songs = Fillable;
        Editor.Batch(() => { foreach (PhoneSongItem song in songs) song.Fill(); });
        Editor.Refresh();
    }

    private void Restore()
    {
        Editor.Batch(() => { foreach (PhoneSongItem song in Editor.Songs.ToList()) song.Restore(); });
        Editor.Refresh();
    }

    private void NotifyCounts()
    {
        Filter?.NotifyState();
        foreach (string name in new[] { nameof(HasSongs), nameof(CanSave), nameof(SaveText), nameof(StopText), nameof(CanRefresh), nameof(RefreshText), nameof(IsAllSelected), nameof(CanFill), nameof(FillText), nameof(SaveHint), nameof(IsWaiting), nameof(Summary), nameof(EmptyText) }) Notify(name);
    }

    private void Show(NoticeKind kind, string text)
    {
        NoticeKind = kind;
        Notice = text;
    }

    private static string Names(IEnumerable<string> titles)
    {
        const int shown = 5;
        List<string> all = titles.Select(t => "\u2022 " + (t.Trim() == "" ? "(no title)" : t)).ToList();
        return string.Join("\n", all.Take(shown)) + (all.Count > shown ? $"\nand {all.Count - shown} more" : "");
    }

    /// <summary>Reads the songs from the phone again. Edits that are not saved stay.</summary>
    public async Task RefreshAsync()
    {
        if (!CanRefresh) return;
        _isRefreshing = true;
        NotifyCounts();
        Show(NoticeKind.Info, $"Reading the songs on the {Device.Name}");
        try
        {
            await _reload();
            if (_isConnected) Show(NoticeKind.Success, $"Up to date with the {Device.Name}: {Messages.Songs(Songs.Count)}");
            else if (IsWaiting) Show(NoticeKind.Info, "");
            else Show(NoticeKind.Error, $"Couldn't read the {Device.Name}. Connect and unlock it, then refresh again");
        }
        finally
        {
            _refreshFailed = !_isConnected;
            _isRefreshing = false;
            NotifyCounts();
            CommandManager.InvalidateRequerySuggested();
        }
    }

    // ---- Save ----

    private void Stop()
    {
        _stop?.Cancel();
        Show(NoticeKind.Info, _isDeleting ? $"Stopping after the current {IPhoneClient.DeleteGroup} songs. Keep the cable plugged in"
            : "Stopping after the current song. Keep the cable plugged in");
    }

    public async Task SaveAsync()
    {
        if (!CanSave) return;
        List<PhoneSongItem> batch = Songs.Where(s => s.IsShown && s.WillSave).ToList();
        int minutes = (int)Math.Ceiling(batch.Count * SecondsPerSong / 60.0);
        int doubtful = batch.Count(s => s.State == EditState.Check);
        if (!Confirm($"{Names(batch.Select(s => s.Title))}\n\nThis edits {Messages.Songs(batch.Count)} on the {Device.Name} and takes about {minutes} min. Keep the cable plugged in.\n\n"
            + (doubtful > 0 ? $"{doubtful} {(doubtful == 1 ? "is" : "are")} still marked \"Check artist\". " : "")
            + "Check the artist names first. Once several songs share an artist, this program can't change that artist again.")) return;

        await ChangePhoneAsync(canStop: true, async stop =>
        {
            foreach (PhoneSongItem song in batch) song.Mark(EditState.Saving, "Waiting");
            Show(NoticeKind.Info, "Getting ready to save. Keep the cable plugged in");
            void ShowProgress(int at)
            {
                Progress = 100.0 * at / batch.Count;
                batch[at].Mark(EditState.Saving, "Saving");
                if (at > 0) batch[at - 1].Mark(EditState.Saving, "Saved");
                if (!stop.IsCancellationRequested) Show(NoticeKind.Info, $"Saving \"{batch[at].Title}\" ({at + 1} of {batch.Count}). Keep the cable plugged in");
            }
            Action<int> report = OnWindow(ShowProgress);
            List<PhoneEdit> edits = batch.Select(s => new PhoneEdit(s.Stored, s.Change)).ToList();
            EditOutcome outcome;
            try { outcome = await Task.Run(() => _phone.Edit(edits, report, stop)); }
            catch (Exception ex) { outcome = new EditOutcome(0, ex); }

            foreach (PhoneSongItem song in batch.Take(outcome.Saved)) song.MarkSaved();
            if (outcome.Error is not null && outcome.Saved < batch.Count) batch[outcome.Saved].HasFailed = true;
            Summarize(batch, outcome);
        });
    }

    // Sent, not posted: a late report must not overwrite the result.
    private static Action<int> OnWindow(Action<int> show)
    {
        SynchronizationContext? window = SynchronizationContext.Current;
        return at =>
        {
            if (window is null) show(at);
            else window.Send(_ => show(at), null);
        };
    }

    private async Task ChangePhoneAsync(bool canStop, Func<CancellationToken, Task> change)
    {
        CanStop = canStop;
        IsSaving = true;
        await _gate.WaitAsync();
        _stop = new CancellationTokenSource();
        try
        {
            Progress = 0;
            await change(_stop.Token);
        }
        finally
        {
            _isDeleting = CanStop = false;
            IsSaving = false;
            _stop.Dispose();
            _stop = null;
            _gate.Release();
            Refresh();
            Editor.Refresh();
            CommandManager.InvalidateRequerySuggested();
        }
        await _reload();
    }

    private void Summarize(List<PhoneSongItem> batch, EditOutcome outcome)
    {
        int left = batch.Count - outcome.Saved;
        if (outcome.Error is { } error)
            Show(NoticeKind.Error, $"Saved {outcome.Saved} of {Messages.Songs(batch.Count)}{(left > 0 ? $", stopped at \"{batch[outcome.Saved].Title}\"" : "")}: {Messages.Describe(error)}");
        else if (left > 0)
            Show(NoticeKind.Info, $"Stopped. Saved {Messages.Songs(outcome.Saved)}, {left} not changed yet");
        else
            Show(NoticeKind.Success, $"Saved {Messages.Songs(outcome.Saved)} and confirmed on the {Device.Name}");
    }

    // ---- Delete ----

    /// <summary>Deletes the selected songs.</summary>
    public async Task DeleteAsync()
    {
        if (!CanDelete) return;
        HashSet<PhoneSongItem> selected = Editor.Songs.ToHashSet();
        List<PhoneSongItem> batch = Songs.Where(s => selected.Contains(s) && s.Stored.IsSynced).ToList(), fromApple = Songs.Where(s => selected.Contains(s) && !s.Stored.IsSynced).ToList();
        if (batch.Count == 0)
        {
            Tell($"Delete {(fromApple.Count == 1 ? "this song" : "these songs")} on the {Device.Name}", Names(fromApple.Select(s => s.Stored.Title))
                + $"\n\n{(fromApple.Count == 1 ? "It" : "They")} came with your Apple Account, and Apple doesn't let a PC delete {(fromApple.Count == 1 ? "it" : "them")}.\n\n"
                + $"1. Open Music on the {Device.Name}.\n2. Touch and hold the song or its album.\n3. Tap \"Delete from Library\".\n4. Click Refresh here.");
            return;
        }
        if (!ConfirmDelete($"Delete {Messages.Songs(batch.Count)} from the {Device.Name}?", Names(batch.Select(s => s.Stored.Title))
            + $"\n\nThis can't be undone. The songs also leave the {Device.Name}'s playlists. Files on this PC are not deleted, but songs that are only on the {Device.Name} will be gone."
            + (fromApple.Count > 0 ? $"\n\n{Messages.Songs(fromApple.Count)} from your Apple Account will stay. Only the Music app on the {Device.Name} can delete {(fromApple.Count == 1 ? "it" : "them")}." : ""))) return;

        _isDeleting = true;
        await ChangePhoneAsync(canStop: batch.Count > IPhoneClient.DeleteGroup, async stop =>
        {
            foreach (PhoneSongItem song in batch) song.Mark(EditState.Saving, "Deleting");
            Show(NoticeKind.Info, "Getting ready to delete. Keep the cable plugged in");
            Action<int> report = OnWindow(done =>
            {
                Progress = 100.0 * done / batch.Count;
                if (!stop.IsCancellationRequested) Show(NoticeKind.Info, $"Deleting {Messages.Songs(batch.Count)}{(done > 0 ? $", {done} done" : "")}. Keep the cable plugged in");
            });
            List<PhoneSong> songs = batch.Select(s => s.Stored).ToList();
            DeleteOutcome outcome;
            try { outcome = await Task.Run(() => _phone.Delete(songs, report, stop)); }
            catch (Exception ex) { outcome = new DeleteOutcome([], ex); }

            HashSet<long> gone = outcome.Deleted.Select(s => s.Id).ToHashSet();
            Songs.Replace(Songs.Where(s => !gone.Contains(s.Stored.Id)));
            SetSelection(Editor.Songs.Where(s => !gone.Contains(s.Stored.Id)).ToList());
            int left = batch.Count - gone.Count;
            if (outcome.Error is { } error)
                Show(NoticeKind.Error, $"Confirmed {gone.Count} of {Messages.Songs(batch.Count)} deleted: {Messages.Describe(error)}");
            else if (left > 0)
                Show(NoticeKind.Info, $"Stopped. Deleted {Messages.Songs(gone.Count)}, {left} still on the {Device.Name}");
            else
                Show(NoticeKind.Success, $"Deleted {Messages.Songs(gone.Count)} from the {Device.Name}");
        });
    }
}
