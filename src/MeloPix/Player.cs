using System.IO;
using System.Windows.Input;
using System.Windows.Media;
using MeloPix.Services;

namespace MeloPix;

public enum PlayState { Stopped, Loading, Playing, Paused }

/// <summary>A row with a play button.</summary>
public interface IPlayable
{
    string Title { get; }
    string Artist { get; }
    TimeSpan Duration { get; }
    /// <summary>False when there is no sound to play, such as a purchase that is not on the phone.</summary>
    bool HasSound { get; }
    PlayState PlayState { get; set; }
}

/// <summary>
/// Lets the user listen to a song before sending, editing or deleting it. A song on this PC plays from its own file.
/// A song on the phone is first copied to a temporary folder; nothing on the phone changes.
/// </summary>
public sealed class Player : Observable, IDisposable
{
    private readonly IAudio _audio;
    private readonly IPhoneClient _phone;
    private readonly SemaphoreSlim _phoneGate;
    private readonly Func<bool> _isPhoneBusy;
    private CancellationTokenSource? _loading;
    private IPlayable? _song;
    private string _problem = "";
    private TimeSpan _length;
    private double _seconds;
    private bool _isSeeking;
    private string? _folder, _copy;
    private int _copies;

    public Player(IAudio audio, IPhoneClient phone, SemaphoreSlim phoneGate, Func<bool> isPhoneBusy)
    {
        (_audio, _phone, _phoneGate, _isPhoneBusy) = (audio, phone, phoneGate, isPhoneBusy);
        ToggleCommand = new RowCommand<IPlayable>(song => _ = ToggleAsync(song), CanToggle);
        PauseCommand = new Command(() => _ = ToggleAsync(Song!), () => Song is not null);
        CloseCommand = new Command(Stop);
        audio.Opened += length =>
        {
            if (length is { } known) Length = known;
            Mark(PlayState.Playing);
        };
        audio.Moved += () => { if (!_isSeeking) ShowPosition(audio.Position.TotalSeconds); };
        audio.Ended += Stop;
        // Windows calls a file that it can't play "not found", so its own words would mislead.
        audio.Failed += error => Fail(error as InvalidWmpVersionException ?? new Exception("Can't be played", error));
    }

    /// <summary>The play button of a row.</summary>
    public ICommand ToggleCommand { get; }
    /// <summary>The play button of the bar.</summary>
    public ICommand PauseCommand { get; }
    public ICommand CloseCommand { get; }

    /// <summary>The song in the bar, or null while nothing plays.</summary>
    public IPlayable? Song { get => _song; private set { if (Set(ref _song, value)) Notify(nameof(IsOpen)); } }
    public bool IsOpen => Song is not null;
    public PlayState State => Song?.PlayState ?? PlayState.Stopped;
    /// <summary>Why the song can't be played, or empty.</summary>
    public string Problem { get => _problem; private set => Set(ref _problem, value); }
    public string LoadingText => Song is PhoneSongItem ? $"Getting the song from the {Device.Name}" : "Opening the file";

    public TimeSpan Length
    {
        get => _length;
        private set { if (Set(ref _length, value)) { Notify(nameof(LengthSeconds)); Notify(nameof(LengthText)); } }
    }
    public double LengthSeconds => Math.Max(1, Length.TotalSeconds);
    public string LengthText => Clock(Length);
    public string TimeText => Clock(TimeSpan.FromSeconds(_seconds));

    /// <summary>Where the song is. Setting it jumps there, or waits for <see cref="EndSeek"/> while the user drags.</summary>
    public double Seconds
    {
        get => _seconds;
        set
        {
            if (State is not (PlayState.Playing or PlayState.Paused) || Math.Abs(value - _seconds) < 0.001) return;
            ShowPosition(value);
            if (!_isSeeking) _audio.Position = TimeSpan.FromSeconds(_seconds);
        }
    }

    public void BeginSeek() => _isSeeking = true;

    public void EndSeek()
    {
        if (!_isSeeking) return;
        _isSeeking = false;
        if (State is PlayState.Playing or PlayState.Paused) _audio.Position = TimeSpan.FromSeconds(_seconds);
    }

    /// <summary>In percent.</summary>
    public double Volume
    {
        get => _audio.Volume * 100;
        set { _audio.Volume = Math.Clamp(value / 100, 0, 1); Notify(nameof(Volume)); }
    }

    private bool CanToggle(IPlayable song) => song == Song && State != PlayState.Stopped || song.HasSound && (song is not PhoneSongItem || !_isPhoneBusy());

    /// <summary>Plays the song, or pauses or resumes it when it is the one in the bar.</summary>
    public async Task ToggleAsync(IPlayable song)
    {
        if (!CanToggle(song)) return;
        switch (song.PlayState)
        {
            case PlayState.Loading: Stop(); break;
            case PlayState.Playing: _audio.Pause(); Mark(PlayState.Paused); break;
            case PlayState.Paused: _audio.Play(); Mark(PlayState.Playing); break;
            default: await StartAsync(song); break;
        }
    }

    private async Task StartAsync(IPlayable song)
    {
        Stop();
        var loading = _loading = new CancellationTokenSource();
        Song = song;
        Length = song.Duration;
        Notify(nameof(LoadingText));
        Mark(PlayState.Loading);
        try
        {
            string path = song is PhoneSongItem stored ? await CopyAsync(stored.Stored, loading.Token) : ((SongItem)song).Info.Path;
            if (loading.IsCancellationRequested) return;
            if (!File.Exists(path)) throw new FileNotFoundException(null, path);
            _audio.Open(path);
        }
        catch (Exception ex) { if (!loading.IsCancellationRequested) Fail(ex); }
        finally { if (loading.IsCancellationRequested) DeleteCopies(); }
    }

    private async Task<string> CopyAsync(PhoneSong song, CancellationToken stop)
    {
        await _phoneGate.WaitAsync(stop);
        try
        {
            _folder ??= Directory.CreateTempSubdirectory("MeloPixPlay").FullName;
            string copy = Path.Combine(_folder, $"{++_copies}{Path.GetExtension(song.File)}");
            _copy = copy;
            await Task.Run(() => _phone.CopySong(song, copy, stop), CancellationToken.None);
            return copy;
        }
        finally { _phoneGate.Release(); }
    }

    /// <summary>Stops and closes the bar.</summary>
    public void Stop()
    {
        Reset();
        Problem = "";
        Song = null;
        Notify(nameof(State));
    }

    /// <summary>Gives the phone up for something more important. A song that already plays from its copy goes on.</summary>
    public void LeavePhone()
    {
        if (Song is PhoneSongItem && State == PlayState.Loading) Stop();
    }

    private void Reset()
    {
        _loading?.Cancel();
        _loading = null;
        _audio.Close();
        _isSeeking = false;
        _copy = null;
        if (Song is not null) Song.PlayState = PlayState.Stopped;
        ShowPosition(0);
        DeleteCopies();
    }

    // The bar stays open to say why.
    private void Fail(Exception error)
    {
        Reset();
        Notify(nameof(State));
        Problem = error switch
        {
            InvalidWmpVersionException => "This edition of Windows has no media player. In Windows Settings, open System > Optional features and add \"Media Feature Pack\"",
            PhoneException or IOException or UnauthorizedAccessException or TimeoutException => Messages.Describe(error),
            _ => "Windows can't play this song. The file may be damaged or copy-protected",
        };
    }

    private void Mark(PlayState state)
    {
        if (Song is null) return;
        Song.PlayState = state;
        Notify(nameof(State));
    }

    private void ShowPosition(double seconds)
    {
        _seconds = Math.Clamp(seconds, 0, LengthSeconds);
        Notify(nameof(Seconds));
        Notify(nameof(TimeText));
    }

    // Windows can hold on to a file for a moment after it was closed. The next song or closing the program tries again.
    private void DeleteCopies()
    {
        if (_folder is null) return;
        foreach (string file in Directory.EnumerateFiles(_folder).Where(f => f != _copy).ToList())
        {
            try { File.Delete(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public void Dispose()
    {
        Stop();
        for (int left = 10; _folder is not null && left > 0; left--)
        {
            try
            {
                Directory.Delete(_folder, recursive: true);
                _folder = null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Thread.Sleep(50); }
        }
    }

    private static string Clock(TimeSpan time) => time.ToString(time.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss");
}
