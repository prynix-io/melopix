using System.Windows.Media;
using System.Windows.Threading;

namespace MeloPix.Services;

/// <summary>Plays one file at a time. All events come on the thread that opened the file.</summary>
public interface IAudio
{
    /// <summary>Opens a file and starts it. Another file that is open is closed first.</summary>
    void Open(string path);
    void Play();
    void Pause();
    void Close();
    TimeSpan Position { get; set; }
    /// <summary>0 to 1.</summary>
    double Volume { get; set; }

    /// <summary>The file plays now. Carries its length when that is known.</summary>
    event Action<TimeSpan?>? Opened;
    /// <summary>Raised a few times a second while a file is open.</summary>
    event Action? Moved;
    event Action? Ended;
    event Action<Exception>? Failed;
}

/// <summary>The player that comes with Windows. The "N" editions sold in Europe lack it until the user adds it.</summary>
public sealed class WindowsAudio : IAudio
{
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private MediaPlayer? _player;
    private double _volume = 0.7;

    public WindowsAudio() => _clock.Tick += (_, _) => Moved?.Invoke();

    public event Action<TimeSpan?>? Opened;
    public event Action? Moved;
    public event Action? Ended;
    public event Action<Exception>? Failed;

    public TimeSpan Position { get => _player?.Position ?? default; set { if (_player is not null) _player.Position = value; } }

    public double Volume
    {
        get => _volume;
        set
        {
            _volume = value;
            if (_player is not null) _player.Volume = value;
        }
    }

    public void Open(string path)
    {
        Close();
        // A new player for every file, so that a late event of the last one can't be taken for this one.
        var player = new MediaPlayer { Volume = _volume };
        _player = player;
        player.MediaOpened += (_, _) =>
        {
            if (player != _player) return;
            _clock.Start();
            Opened?.Invoke(player.NaturalDuration.HasTimeSpan ? player.NaturalDuration.TimeSpan : null);
        };
        player.MediaEnded += (_, _) => { if (player == _player) Ended?.Invoke(); };
        player.MediaFailed += (_, e) => { if (player == _player) Failed?.Invoke(e.ErrorException); };
        player.Open(new Uri(path));
        player.Play();
    }

    public void Play() => _player?.Play();
    public void Pause() => _player?.Pause();

    public void Close()
    {
        _clock.Stop();
        _player?.Close();
        _player = null;
    }
}
