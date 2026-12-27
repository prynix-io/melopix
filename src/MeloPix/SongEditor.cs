namespace MeloPix;

/// <summary>The edit panel for songs that are still on the PC.</summary>
public sealed class SongEditor : SelectionEditor<SongItem>
{
    public override bool CanEdit => HasSongs && Songs.All(s => s.CanEdit);
    public string LockedText => !HasSongs || CanEdit ? ""
        : Songs.Any(s => s.Status == SongStatus.Sending) ? "Sending. You can edit again when it is done" : $"Already sent. Edit it in the \"Songs on {Device.Name}\" tab";
    public string Subheading => IsSingle ? Songs[0].FileName : IsSeveral ? "Applies to every selected song" : "";

    public string Title { get => Common(s => s.Title); set => Apply(Title, value, (s, v) => s.Title = v, nameof(TitleHint)); }
    public string Artist { get => Common(s => s.Artist); set => Apply(Artist, value, (s, v) => s.Artist = v, nameof(ArtistHint)); }
    public string Album { get => Common(s => s.Album); set => Apply(Album, value, (s, v) => s.Album = v, nameof(AlbumHint)); }
    public string AlbumArtist { get => Common(s => s.AlbumArtist); set => Apply(AlbumArtist, value, (s, v) => s.AlbumArtist = v, nameof(AlbumArtistHint)); }
    public string Genre { get => Common(s => s.Genre); set => Apply(Genre, value, (s, v) => s.Genre = v, nameof(GenreHint)); }
    public string Year { get => Common(s => Text(s.Year)); set => Apply(Year, value, (s, v) => s.Year = Number(v), nameof(YearHint)); }
    public string Track { get => Common(s => Text(s.Track)); set => Apply(Track, value, (s, v) => s.Track = Number(v), nameof(TrackHint)); }

    public string TitleHint => Hint(s => s.Title);
    public string ArtistHint => Hint(s => s.Artist);
    public string AlbumHint => Hint(s => s.Album);
    public string AlbumArtistHint => Hint(s => s.AlbumArtist);
    public string GenreHint => Hint(s => s.Genre);
    public string YearHint => Hint(s => Text(s.Year));
    public string TrackHint => Hint(s => Text(s.Track));

}
