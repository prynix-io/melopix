namespace MeloPix;

/// <summary>
/// The edit panel. Every keystroke goes straight to the selected songs, so there is nothing to save and nothing to
/// lose when the selection changes. A field with different values shows empty with a hint until something is typed.
/// </summary>
public abstract class SelectionEditor<T> : Observable
{
    private IReadOnlyList<T> _songs = [];

    public IReadOnlyList<T> Songs
    {
        get => _songs;
        set { _songs = value; Notify(""); }
    }

    /// <summary>Runs a change to many songs; the list hooks in here to check itself once afterwards.</summary>
    public Action<Action> Batch { get; set; } = change => change();

    /// <summary>The genres to offer. The list hooks in here because it knows which ones are in use.</summary>
    public Func<IReadOnlyList<GenreChoice>> GenreChoices { get; set; } = () => Genres.Choices([], []);

    /// <summary>Told before a field changes, with the name of its hint.</summary>
    public Action<string> Editing { get; set; } = _ => { };

    public bool HasSongs => _songs.Count > 0;
    public bool IsSingle => _songs.Count == 1;
    public bool IsSeveral => _songs.Count > 1;
    public abstract bool CanEdit { get; }
    public string Heading => IsSeveral ? $"Edit {_songs.Count} songs together" : "Edit song details";

    public void Refresh() => Notify("");

    private bool IsMixed(Func<T, string> get) => _songs.Select(get).Distinct().Skip(1).Any();
    protected string Common(Func<T, string> get) => HasSongs && !IsMixed(get) ? get(_songs[0]) : "";
    protected string Hint(Func<T, string> get) => IsMixed(get) ? "Mixed" : "";

    protected static string Text(int number) => number > 0 ? number.ToString() : "";
    protected static int Number(string text) =>
        int.TryParse(new string(text.Where(char.IsAsciiDigit).Take(4).ToArray()), out int number) ? number : 0;

    protected void Apply(string current, string value, Action<T, string> set, string hint)
    {
        if (!CanEdit || value == current) return;
        Editing(hint);
        Batch(() => { foreach (T song in _songs) set(song, value); });
        Notify(hint);
    }
}
