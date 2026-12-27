namespace MeloPix;

/// <summary>What to call the connected device in the window: iPhone, iPad or iPod touch.</summary>
public sealed class Device : Observable
{
    public static Device Current { get; } = new();
    public static string Name { get; private set; } = "iPhone";

    public string SongsTab => $"Songs on {Name}";
    public string PhotosTab => $"Photos on {Name}";
    public string SkipKnown => $"Skip photos already on the {Name}, even under another name";
    public string SkipKnownHint => $"Compares the photos themselves with those on the {Name}. Photos that iTunes synced don't count. Needs the cable";
    public string PhotosRefreshHint => $"Read the photos from the {Name} again (F5)";
    public string SetUp => $"Set up {Name}";
    public string TitleFormat => $"Title format on {Name}";
    public string ClearAllHint => $"Empty the list. The files stay on this PC, and songs on the {Name} stay there";
    public string ClearSentHint => $"Remove sent songs from the list. They stay on the {Name}";
    public string FillHint => $"Reads the artist from titles like \"Artist - Title\". Nothing changes on the {Name} until you save";
    public string RefreshHint => $"Read the songs from the {Name} again (F5). Changes you have not saved stay";
    public string DeleteHint => $"Delete the ticked songs from the {Name} (Delete key). Asks first";
    public string NoSoundHint => $"This song isn't downloaded to the {Name}, so there is nothing to play";
    public string BusyHint => $"Wait until the work on the {Name} is done";
    public string Delete => $"Delete from {Name}";

    /// <summary>Takes the kind that Apple's driver reports. True when that changed the name.</summary>
    public bool Is(string? kind)
    {
        // Keep the last name when nothing is known, for example while no device is connected.
        if (string.IsNullOrEmpty(kind)) return false;
        string name = kind switch { "iPad" => "iPad", "iPod" => "iPod touch", _ => "iPhone" };
        if (name == Name) return false;
        Name = name;
        Notify("");
        return true;
    }
}
