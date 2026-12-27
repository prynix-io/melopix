using System.IO;
using MeloPix.Services;

namespace MeloPix.Tests;

public sealed class FakeAudio : IAudio
{
    public string? Path { get; private set; }
    public bool IsPlaying { get; private set; }
    public void Open(string path) { (Path, IsPlaying, Position) = (path, true, default); Opened?.Invoke(TimeSpan.FromSeconds(200)); }
    public void Play() => IsPlaying = true;
    public void Pause() => IsPlaying = false;
    public void Close() => (Path, IsPlaying) = (null, false);
    public TimeSpan Position { get; set; }
    public double Volume { get; set; } = 0.7;
    public event Action<TimeSpan?>? Opened;
    public event Action? Moved;
    public event Action? Ended;
    public event Action<Exception>? Failed;
    public void MoveTo(double seconds) { Position = TimeSpan.FromSeconds(seconds); Moved?.Invoke(); }
    public void End() => Ended?.Invoke();
    public void Fail(Exception error) => Failed?.Invoke(error);
}

public sealed class PlayerTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory().FullName;
    private readonly FakePhone _phone = new();
    private readonly FakeAudio _audio = new();
    private readonly MainViewModel _model;
    private Player Player => _model.Player;

    public PlayerTests() => _model = new MainViewModel(_phone, _audio);

    public void Dispose()
    {
        Player.Dispose();
        Directory.Delete(_folder, true);
    }

    private async Task<SongItem[]> AddAsync(params string[] names)
    {
        await _model.AddAsync(names.Select(n => TagTests.MakeMp3(_folder, n + ".mp3", f => f.Tag.Title = n)));
        return [.. _model.Songs];
    }

    private async Task<PhoneSongItem[]> ConnectAsync(params string[] titles)
    {
        foreach (string title in titles) _phone.Songs.Add(new PhoneSong(_phone.Songs.Count + 1, title, "A", "B", 90_000, "Music/F00/" + title + ".mp3"));
        await _model.RefreshPhoneAsync();
        return [.. _model.PhoneSongs.Songs.OrderBy(s => s.Stored.Id)];
    }

    [Fact]
    public async Task A_song_on_this_PC_plays_pauses_and_goes_on()
    {
        SongItem song = (await AddAsync("a"))[0];
        await Player.ToggleAsync(song);
        Assert.Equal((song.Info.Path, PlayState.Playing, "3:20"), (_audio.Path, song.PlayState, Player.LengthText));
        _audio.MoveTo(65);
        Assert.Equal("1:05", Player.TimeText);
        await Player.ToggleAsync(song);
        Assert.Equal((false, PlayState.Paused, true), (_audio.IsPlaying, song.PlayState, Player.IsOpen));
        await Player.ToggleAsync(song);
        Assert.Equal((true, 65), (_audio.IsPlaying, _audio.Position.TotalSeconds));
    }

    [Fact]
    public async Task Only_one_song_plays_and_the_bar_closes_at_the_end()
    {
        SongItem[] songs = await AddAsync("a", "b");
        await Player.ToggleAsync(songs[0]);
        await Player.ToggleAsync(songs[1]);
        Assert.Equal((PlayState.Stopped, PlayState.Playing), (songs[0].PlayState, songs[1].PlayState));
        _audio.End();
        Assert.Equal((PlayState.Stopped, false), (songs[1].PlayState, Player.IsOpen));
    }

    [Fact]
    public async Task Dragging_the_position_jumps_only_when_it_is_let_go()
    {
        await Player.ToggleAsync((await AddAsync("a"))[0]);
        Player.BeginSeek();
        Player.Seconds = 100;
        _audio.MoveTo(3);
        Assert.Equal((100, 3), (Player.Seconds, _audio.Position.TotalSeconds));
        Player.EndSeek();
        Assert.Equal(100, _audio.Position.TotalSeconds);
        Player.Seconds = 20;
        Assert.Equal(20, _audio.Position.TotalSeconds);
    }

    [Fact]
    public async Task A_missing_or_broken_file_is_explained_and_can_be_tried_again()
    {
        SongItem song = (await AddAsync("a"))[0];
        File.Move(song.Info.Path, song.Info.Path + "x");
        await Player.ToggleAsync(song);
        Assert.Contains("no longer on this PC", Player.Problem);
        Assert.Equal((true, PlayState.Stopped), (Player.IsOpen, song.PlayState));
        File.Move(song.Info.Path + "x", song.Info.Path);
        await Player.ToggleAsync(song);
        Assert.Equal(("", PlayState.Playing), (Player.Problem, song.PlayState));
        _audio.Fail(new FileNotFoundException());
        Assert.Contains("can't play this song", Player.Problem);
        _audio.Fail(new System.Windows.Media.InvalidWmpVersionException());
        Assert.Contains("Media Feature Pack", Player.Problem);
    }

    [Fact]
    public async Task A_song_that_leaves_the_list_stops()
    {
        SongItem[] songs = await AddAsync("a", "b");
        await Player.ToggleAsync(songs[0]);
        _model.SetSelection([songs[1]]);
        _model.RemoveCommand.Execute(null);
        Assert.True(Player.IsOpen);
        _model.SetSelection([songs[0]]);
        _model.RemoveCommand.Execute(null);
        Assert.Equal((false, null), (Player.IsOpen, _audio.Path));
    }

    [Fact]
    public async Task A_song_on_the_phone_plays_from_a_copy_that_is_deleted_afterwards()
    {
        PhoneSongItem[] songs = await ConnectAsync("a", "b");
        await Player.ToggleAsync(songs[0]);
        string first = _audio.Path!;
        Assert.Equal(("a", ".mp3", PlayState.Playing), (File.ReadAllText(first), Path.GetExtension(first), songs[0].PlayState));
        await _model.PhoneSongs.RefreshAsync();
        Assert.Equal(PlayState.Playing, songs[0].PlayState);
        await Player.ToggleAsync(songs[1]);
        Assert.False(File.Exists(first));
        string second = _audio.Path!;
        // Without the phone its table is empty, so nothing would show what is playing.
        _phone.Problem = new PhoneException(PhoneProblem.NoPhone, "x");
        await _model.RefreshPhoneAsync();
        Assert.Equal((false, false), (Player.IsOpen, File.Exists(second)));
        Player.Dispose();
        Assert.False(Directory.Exists(Path.GetDirectoryName(second)));
    }

    [Fact]
    public async Task Stopping_while_the_copy_is_made_frees_the_phone()
    {
        PhoneSongItem[] songs = await ConnectAsync("a", "b");
        var started = new TaskCompletionSource();
        _phone.OnCopy = (song, path, stop) =>
        {
            if (song.Title == "b") { File.WriteAllText(path, "b"); return; }
            started.SetResult();
            stop.WaitHandle.WaitOne(5000);
            stop.ThrowIfCancellationRequested();
        };
        Task first = Player.ToggleAsync(songs[0]);
        await started.Task;
        Assert.Equal(PlayState.Loading, songs[0].PlayState);
        await Player.ToggleAsync(songs[1]);
        await first;
        Assert.Equal((PlayState.Stopped, PlayState.Playing, ""), (songs[0].PlayState, songs[1].PlayState, Player.Problem));
    }

    [Fact]
    public async Task Changing_the_phone_goes_before_listening()
    {
        PhoneSongItem[] songs = await ConnectAsync("a", "b");
        await Player.ToggleAsync(songs[1]);
        bool? canStart = null, canPause = null;
        _phone.OnDelete = _ => (canStart, canPause) = (Player.ToggleCommand.CanExecute(songs[0]), Player.ToggleCommand.CanExecute(songs[1]));
        _model.PhoneSongs.ConfirmDelete = (_, _) => true;
        _model.PhoneSongs.SetSelection([songs[0]]);
        await _model.PhoneSongs.DeleteAsync();
        Assert.Equal((false, true, PlayState.Playing), (canStart, canPause, songs[1].PlayState));
        Assert.Single(_model.PhoneSongs.Songs);
    }

    [Fact]
    public async Task A_song_without_audio_has_no_working_button()
    {
        _phone.Songs.Add(new PhoneSong(9, "bought", "U2", "S", 1, "") { IsSynced = false });
        PhoneSongItem song = (await ConnectAsync())[0];
        Assert.False(Player.ToggleCommand.CanExecute(song));
        await Player.ToggleAsync(song);
        Assert.False(Player.IsOpen);
    }

    [Fact]
    public async Task A_cable_that_comes_loose_is_explained()
    {
        PhoneSongItem song = (await ConnectAsync("a"))[0];
        _phone.OnCopy = (_, _, _) => throw new PhoneException(PhoneProblem.Disconnected, "x");
        await Player.ToggleAsync(song);
        Assert.StartsWith("Lost the connection", Player.Problem);
    }
}
