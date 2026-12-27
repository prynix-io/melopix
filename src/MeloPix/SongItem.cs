using MeloPix.Services;

namespace MeloPix;

public enum SongStatus { Ready, Invalid, Duplicate, Sending, Sent, Failed }

/// <summary>One row of the table.</summary>
public sealed class SongItem(SongInfo original) : Observable, IFilterRow, IPlayable
{
    private SongInfo _info = original;
    private SongStatus _status;
    private string _statusText = "Ready";
    private bool _isDropTarget;
    private int _albumColour;

    public bool IsShown { get; set; } = true;

    /// <summary>How many album colours the theme has.</summary>
    public const int AlbumColours = 8;
    public int AlbumColour { get => _albumColour; set => Set(ref _albumColour, value); }

    /// <summary>The song as it would be sent, with the user's edits.</summary>
    public SongInfo Info => _info;
    public SongInfo Original { get; private set; } = original;
    public TimeSpan Duration => _info.Duration;
    public bool HasSound => true;
    private PlayState _playState;
    public PlayState PlayState { get => _playState; set => Set(ref _playState, value); }
    public string FileName => System.IO.Path.GetFileName(_info.Path);
    public string DurationText => _info.Duration.TotalHours >= 1 ? _info.Duration.ToString(@"h\:mm\:ss") : _info.Duration.ToString(@"m\:ss");

    /// <summary>True when the number came from the row order, not from the file or the user.</summary>
    public bool AutoNumbered { get; set; }

    public string Title { get => _info.Title; set => Change(_info with { Title = value ?? "" }); }
    public string Artist { get => _info.Artist; set => Change(_info with { Artist = value ?? "" }); }
    public string Album { get => _info.Album; set => Change(_info with { Album = value ?? "" }); }
    public string AlbumArtist { get => _info.AlbumArtist; set => Change(_info with { AlbumArtist = value ?? "" }); }
    public string Genre { get => _info.Genre; set => Change(_info with { Genre = value ?? "" }); }
    public int Year { get => _info.Year; set => Change(_info with { Year = value }); }
    public int Track
    {
        get => _info.Track;
        set { AutoNumbered = false; Change(_info with { Track = value }); }
    }
    public string TrackText => _info.Track > 0 ? _info.Track.ToString() : "";

    /// <summary>Raised before any edit, with the song as it will be.</summary>
    public event Action<SongItem, SongInfo>? Editing;
    /// <summary>Raised after any edit.</summary>
    public event Action? Edited;

    /// <summary>True when closing the program would lose something the user typed or chose.</summary>
    public bool IsEdited => CanEdit && (_info with { Track = Original.Track, Disc = Original.Disc } != Original
        || !AutoNumbered && _info.Track != Original.Track || Language != TextLanguage.AsStored && _thaiFix is null);

    /// <summary>Everything an edit can change, for undo.</summary>
    public sealed record Memento(SongInfo Info, SongInfo Original, bool AutoNumbered, TextLanguage Language, bool AmongThai, SongInfo? BeforeRepair, (string, string)? ThaiFix);

    public Memento Save() => new(_info, Original, AutoNumbered, Language, _amongThai, _beforeRepair, _thaiFix);

    public void Load(Memento state)
    {
        (_info, Original, AutoNumbered, Language, _amongThai, _beforeRepair, _thaiFix) =
            (state.Info, state.Original, state.AutoNumbered, state.Language, state.AmongThai, state.BeforeRepair, state.ThaiFix);
        Notify("");
    }

    public SongStatus Status { get => _status; private set { if (Set(ref _status, value)) Notify(nameof(CanEdit)); } }
    public string StatusText { get => _statusText; private set => Set(ref _statusText, value); }
    /// <summary>Editing a song that is already on the phone would only change this list.</summary>
    public bool CanEdit => Status is not (SongStatus.Sent or SongStatus.Sending);
    public bool IsDropTarget { get => _isDropTarget; set => Set(ref _isDropTarget, value); }

    public void Number(int track)
    {
        AutoNumbered = true;
        // The new order runs through the whole album, so disc numbers would break it up again.
        Change(_info with { Track = track, Disc = 0 });
    }

    public void Restore()
    {
        AutoNumbered = false;
        Change(Original);
    }

    private bool _amongThai;
    private SongInfo? _beforeRepair;
    private (string Before, string After)? _thaiFix;

    /// <summary>An example of a name <see cref="RepairThai"/> changed, or null when it changed none.</summary>
    public (string Before, string After)? ThaiFix => CanEdit ? _thaiFix : null;

    public void UndoThai()
    {
        if (ThaiFix is not null && _beforeRepair is { } stored) ReadAgain(stored, TextLanguage.AsStored);
    }

    /// <summary>Repaired text becomes the new starting point, so "restore" does not bring garbled names back.</summary>
    public void RepairThai(bool amongThai = false)
    {
        _amongThai |= amongThai;
        if (!CanEdit || ThaiRepairPreview() is not { } example) return;
        SongInfo stored = Original;
        ReadAgain(ThaiText.Repair(stored, _amongThai)!, TextLanguage.Thai);
        (_beforeRepair, _thaiFix) = (stored, example);
    }

    /// <summary>The language the file's old names are read in.</summary>
    public TextLanguage Language { get; private set; } = TextLanguage.AsStored;

    /// <summary>Takes over names that were read again in another language. Names the user typed stay.</summary>
    public void ReadAgain(SongInfo read, TextLanguage language)
    {
        if (!CanEdit) return;
        (_beforeRepair, _thaiFix) = (null, null);
        Language = language;
        string Pick(string now, string before, string after) => now == before ? after : now;
        SongInfo old = Original;
        Original = old with { Title = read.Title, Artist = read.Artist, Album = read.Album, AlbumArtist = read.AlbumArtist, Genre = read.Genre };
        Change(_info with
        {
            Title = Pick(_info.Title, old.Title, read.Title), Artist = Pick(_info.Artist, old.Artist, read.Artist),
            Album = Pick(_info.Album, old.Album, read.Album), AlbumArtist = Pick(_info.AlbumArtist, old.AlbumArtist, read.AlbumArtist),
            Genre = Pick(_info.Genre, old.Genre, read.Genre),
        });
    }

    public (string Before, string After)? ThaiRepairPreview()
    {
        // Once the user has chosen a language, do not suggest another.
        if (Language != TextLanguage.AsStored || ThaiText.Repair(Original, _amongThai) is not { } repaired) return null;
        // Names the user typed over stay.
        return Names(Original).Zip(Names(repaired), Names(_info)).Where(n => n.First != n.Second && n.Third == n.First)
            .Select(n => ((string, string)?)(n.First, n.Second)).FirstOrDefault();
    }

    /// <summary>True when a name is in an old format and only the user can tell its language.</summary>
    public bool IsUnreadable => CanEdit && Language == TextLanguage.AsStored && _info.HasOldText && Names(_info).Any(ThaiText.IsUnreadable)
        && ThaiRepairPreview() is null;

    public string UnreadableName => Names(_info).First(ThaiText.IsUnreadable);

    private static string[] Names(SongInfo song) => [song.Title, song.Artist, song.Album, song.AlbumArtist, song.Genre];

    public void SetStatus(SongStatus status, string text)
    {
        Status = status;
        StatusText = text;
    }

    private void Change(SongInfo info)
    {
        if (!CanEdit || info == _info) return;
        Editing?.Invoke(this, info);
        _info = info;
        Notify("");
        Edited?.Invoke();
    }
}
