using MeloPix.Services;

namespace MeloPix;

public enum EditState { Unchanged, FromApple, NoArtist, Edited, Check, Invalid, Saving, Failed }

/// <summary>One status and what it means, for the list in the panel.</summary>
public sealed record StatusHelp(EditState State, string StateText, string StateHelp)
{
    public static IReadOnlyList<StatusHelp> All =>
    [
        Of(EditState.Unchanged, "No change"), Of(EditState.FromApple, "From Apple"), Of(EditState.NoArtist, "No artist"), Of(EditState.Edited, "Not saved yet"),
        Of(EditState.Check, "Check artist"), Of(EditState.Invalid, "Enter\u2026 or Spell as\u2026"), Of(EditState.Failed, "Save failed"),
    ];

    private static StatusHelp Of(EditState state, string text) => new(state, text, For(state));

    public static string For(EditState state) => state switch
    {
        EditState.Unchanged => $"The row shows exactly what is on the {Device.Name}.",
        EditState.FromApple => $"This song came with the Apple Account, not from a PC. Only the Music app on the {Device.Name} can delete it.",
        EditState.NoArtist => $"The {Device.Name} has no artist for this song.",
        EditState.Edited => $"You changed this song here, but not on the {Device.Name} yet. Click Save to write it.",
        EditState.Check => "Not saved yet. The artist was read from the title and may be wrong, so look at it before you save.",
        EditState.Invalid => "Something has to be typed or spelled differently before this song can be saved.",
        EditState.Failed => "Saving stopped at this song. The reason is below the table.",
        _ => "Keep the cable plugged in.",
    };
}

/// <summary>One song on the phone. It shows what the phone holds until the user changes something.</summary>
public sealed class PhoneSongItem : Observable, IFilterRow, IPlayable
{
    private ArtistGuess? _guess;
    private string _title = "", _artist = "", _album = "", _albumArtist = "", _genre = "";
    private int _year, _track;
    private bool _isDoubtful;
    private EditState _state;
    private string _stateText = "";

    public PhoneSongItem(PhoneSong stored, ArtistGuess? guess)
    {
        (Stored, _guess) = (stored, guess);
        ShowStored();
    }

    /// <summary>True when the title shows an artist that the phone does not have.</summary>
    public bool CanFill => _guess is not null && LacksArtist && CanChangeArtist && _artist.Trim() == "";

    /// <summary>Takes the artist from the title. Like every change, it has to be saved to reach the phone.</summary>
    public void Fill()
    {
        if (!CanFill) return;
        _artist = _albumArtist = _guess!.Artist;
        // Artist and album have to be saved together. Named after the artist, the album keeps their songs in one place.
        if (_album.Trim() == "") _album = _guess.Artist;
        _isDoubtful = !_guess.IsSure;
        HasFailed = false;
        Notify("");
        Edited?.Invoke();
    }

    public bool IsShown { get; set; } = true;

    public TimeSpan Duration => TimeSpan.FromMilliseconds(Stored.Milliseconds);
    public bool HasSound => Stored.File != "";
    private PlayState _playState;
    public PlayState PlayState { get => _playState; set => Set(ref _playState, value); }

    /// <summary>The song as it is on the phone now.</summary>
    public PhoneSong Stored { get; private set; }

    public string Title { get => _title; set => Edit(ref _title, value ?? ""); }
    public string Album { get => _album; set => Edit(ref _album, value ?? "", isName: true); }
    public string AlbumArtist { get => _albumArtist; set { if (CanChangeArtist) Edit(ref _albumArtist, value ?? "", isName: true); } }
    public string Genre { get => _genre; set => Edit(ref _genre, string.IsNullOrWhiteSpace(value) && Stored.Genre.Trim() == "" ? Stored.Genre : value ?? ""); }
    public int Year { get => _year; set => Edit(ref _year, value); }
    public int Track { get => _track; set => Edit(ref _track, value); }
    public string Artist
    {
        get => _artist;
        set
        {
            value ??= "";
            if (!CanChangeArtist || value == _artist) return;
            // Names that were only filled in to match the artist keep following it.
            if (_albumArtist == _artist || _albumArtist.Trim() == "") _albumArtist = value;
            if (Stored.Album.Trim() == "" && (_album == _artist || _album.Trim() == "")) _album = value;
            Edit(ref _artist, value, isName: true);
        }
    }

    /// <summary>False when other songs share the artist: the phone would rename it for all of them.</summary>
    public bool CanChangeArtist => Stored.CanChangeGroup && Stored.IsSynced;
    public bool LacksArtist => Stored.Artist.Trim() == "";
    private bool ChangesGroup => (_artist, _album, _albumArtist) != (Stored.Artist, Stored.Album, Stored.AlbumArtist);
    public bool IsTitleChanged => _title != Stored.Title;
    public bool IsArtistChanged => _artist != Stored.Artist;
    public bool IsAlbumChanged => _album != Stored.Album;
    public string StoredTitle => OnPhone(Stored.Title);
    public string StoredArtist => OnPhone(Stored.Artist);
    public string StoredAlbum => OnPhone(Stored.Album);
    private static string OnPhone(string name) => $"Not saved yet. On the {Device.Name}: {(name.Trim() == "" ? "(blank)" : name)}";
    public bool HasChanges => _title != Stored.Title || ChangesGroup || (_genre, _year, _track) != (Stored.Genre, Stored.Year, Stored.Track);

    public SongEdit Change => new()
    {
        Title = _title.Trim() != Stored.Title ? _title.Trim() : null,
        Group = ChangesGroup ? new SongGroup(Trimmed(_artist, Stored.Artist), Trimmed(_album, Stored.Album), Trimmed(_albumArtist, Stored.AlbumArtist)) : null,
        Genre = _genre != Stored.Genre ? _genre.Trim() : null,
        Year = _year != Stored.Year ? _year : null,
        Track = _track != Stored.Track ? _track : null,
    };

    /// <summary>What is missing before this can be saved, or null.</summary>
    public string? Missing => _title.Trim() == "" ? "Enter a title"
        // The phone has no way to empty a genre again.
        : _genre != Stored.Genre && _genre.Trim() == "" ? "Enter a genre" : !ChangesGroup ? null
        : _artist.Trim() == "" ? "Enter an artist" : _album.Trim() == "" ? "Enter an album" : _albumArtist.Trim() == "" ? "Enter album artist" : null;

    public bool WillSave => HasChanges && State != EditState.Invalid;
    public bool HasFailed { get; set; }
    public EditState State { get => _state; private set => Set(ref _state, value); }
    public string StateText { get => _stateText; private set => Set(ref _stateText, value); }
    public string StateHelp => StatusHelp.For(State);

    public event Action? Edited;

    /// <summary>Works out the state. <paramref name="problem"/> is something only the whole list can know.</summary>
    public void Judge(string? problem)
    {
        (EditState state, string text) = !Stored.IsSynced ? (EditState.FromApple, "From Apple")
            : !HasChanges ? LacksArtist ? (EditState.NoArtist, "No artist") : (EditState.Unchanged, "No change")
            : (Missing ?? problem) is { } wrong ? (EditState.Invalid, wrong)
            : HasFailed ? (EditState.Failed, "Save failed")
            : _isDoubtful ? (EditState.Check, "Check artist")
            : (EditState.Edited, "Not saved yet");
        Mark(state, text);
    }

    public void Mark(EditState state, string text)
    {
        State = state;
        StateText = text;
        Notify(nameof(StateHelp));
    }

    /// <summary>Takes over what the phone reports, keeping edits that are not saved yet.</summary>
    public void Update(PhoneSong stored, ArtistGuess? guess)
    {
        (Stored, _guess) = (stored, guess);
        Notify(nameof(CanChangeArtist));
    }

    public void MarkSaved()
    {
        SongEdit change = Change;
        Stored = Stored with { Title = change.Title ?? Stored.Title, Genre = change.Genre ?? Stored.Genre, Year = change.Year ?? Stored.Year, Track = change.Track ?? Stored.Track };
        if (change.Group is { } group) Stored = Stored with { Artist = group.Artist, Album = group.Album, AlbumArtist = group.AlbumArtist };
        Restore();
    }

    /// <summary>Back to the names on the phone.</summary>
    public void Restore()
    {
        ShowStored();
        _isDoubtful = HasFailed = false;
        Notify("");
        Edited?.Invoke();
    }

    private void ShowStored() => (_title, _artist, _album, _albumArtist, _genre, _year, _track) =
        (Stored.Title, Stored.Artist, Stored.Album, Stored.AlbumArtist, Stored.Genre, Stored.Year, Stored.Track);

    // Changing the genre of many songs does not mean the artists guessed for them were looked at.
    private void Edit<T>(ref T field, T value, bool isName = false)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        HasFailed = false;
        if (isName) _isDoubtful = false;
        Notify("");
        Edited?.Invoke();
    }

    // Some names on the phone are a single space. Leave those exactly as they are.
    private static string Trimmed(string text, string stored) => text == stored ? text : text.Trim();
}

/// <summary>The edit panel for songs on the phone.</summary>
public sealed class PhoneSongEditor : SelectionEditor<PhoneSongItem>
{
    private bool _isLocked;

    public bool IsLocked { get => _isLocked; set { _isLocked = value; Notify(""); } }
    public override bool CanEdit => HasSongs && !IsLocked && Songs.All(s => s.Stored.IsSynced);
    public bool CanEditArtist => CanEdit && Songs.All(s => s.CanChangeArtist);
    public string Subheading => !HasSongs ? "" : IsSeveral ? "Applies to every selected song"
        : $"On the {Device.Name} now\n{Shown(Songs[0].Stored.Title)}\nArtist: {Shown(Songs[0].Stored.Artist)} · Album: {Shown(Songs[0].Stored.Album)}";
    /// <summary>The selected song, for its status.</summary>
    public PhoneSongItem? Current => IsSingle ? Songs[0] : null;
    public string LockedText => IsLocked ? $"Working on the {Device.Name}. You can edit again when it is done"
        : Songs.Any(s => !s.Stored.IsSynced) ? IsSeveral ? "Some of these songs came with your Apple Account and can't be edited here. Untick those marked \"From Apple\" to edit the others."
            : $"This song came with your Apple Account, so it can't be edited here. To delete it, open Music on the {Device.Name}, touch and hold the song or its album, then tap \"Delete from Library\"."
        : HasSongs && !CanEditArtist ? $"Other songs on the {Device.Name} share this artist, and a new name would change them all. You can still edit the other fields." : "";

    public string Title { get => Common(s => s.Title); set => Apply(Title, value, (s, v) => s.Title = v, nameof(TitleHint)); }
    public string Artist { get => Common(s => s.Artist); set { Apply(Artist, value, (s, v) => s.Artist = v, nameof(ArtistHint)); Follow(); } }
    public string Album { get => Common(s => s.Album); set => Apply(Album, value, (s, v) => s.Album = v, nameof(AlbumHint)); }
    public string AlbumArtist { get => Common(s => s.AlbumArtist); set => Apply(AlbumArtist, value, (s, v) => s.AlbumArtist = v, nameof(AlbumArtistHint)); }

    public string Genre { get => Common(s => s.Genre.Trim()); set => Apply(Genre, value, (s, v) => s.Genre = v, nameof(GenreHint)); }
    public string Year { get => Common(s => Text(s.Year)); set => Apply(Year, value, (s, v) => s.Year = Number(v), nameof(YearHint)); }
    public string Track { get => Common(s => Text(s.Track)); set => Apply(Track, value, (s, v) => s.Track = Number(v), nameof(TrackHint)); }

    public string TitleHint => Hint(s => s.Title);
    public string ArtistHint => Hint(s => s.Artist);
    public string AlbumHint => Hint(s => s.Album);
    public string AlbumArtistHint => Hint(s => s.AlbumArtist);

    public string GenreHint => Hint(s => s.Genre.Trim());
    public string YearHint => Hint(s => Text(s.Year));
    public string TrackHint => Hint(s => Text(s.Track));

    private void Follow()
    {
        foreach (string name in new[] { nameof(Album), nameof(AlbumHint), nameof(AlbumArtist), nameof(AlbumArtistHint) }) Notify(name);
    }

    private static string Shown(string name) => name.Trim() == "" ? "(blank)" : name;
}
