using MeloPix.Services;

namespace MeloPix.Tests;

public sealed class FakePhone : IPhoneClient
{
    public List<PhoneSong> Songs { get; } = [];
    public long Free { get; set; } = 10_000_000_000;
    public Exception? Problem { get; set; }
    public Func<int, SendOutcome?>? OnSend { get; set; }
    public List<IReadOnlyList<OutgoingSong>> Sends { get; } = [];

    public string FindPhone() => Problem is null ? Id : throw Problem;
    public string Id { get; set; } = "phone";
    /// <summary>A phone that is found, but whose music can not be read.</summary>
    public Exception? ReadProblem { get; set; }
    public PhoneSnapshot Read() => ReadProblem is not null ? throw ReadProblem : Problem is null ? new PhoneSnapshot("iPhone ทดสอบ", "27.3", Free, Songs.ToList()) { Device = Kind } : throw Problem;
    public string? Kind { get; set; }
    /// <summary>What copying a song does. By default it writes a small file.</summary>
    public Action<PhoneSong, string, CancellationToken>? OnCopy { get; set; }
    public void CopySong(PhoneSong song, string path, CancellationToken stop)
    {
        if (OnCopy is null) File.WriteAllText(path, song.Title); else OnCopy(song, path, stop);
    }
    /// <summary>What setting up does. By default it works, like on a new phone.</summary>
    public Action? OnPrepare { get; set; }
    public int Prepared { get; private set; }
    public void Prepare()
    {
        Prepared++;
        if (OnPrepare is null) Problem = null; else OnPrepare();
    }

    public SendOutcome Send(IReadOnlyList<OutgoingSong> songs, Action<int, long> progress)
    {
        Sends.Add(songs);
        if (OnSend?.Invoke(Sends.Count) is { } outcome) return outcome;
        for (int i = 0; i < songs.Count; i++)
        {
            progress(i, new FileInfo(songs[i].Path).Length);
            Songs.Add(new PhoneSong(Songs.Count + 1, songs[i].Title, songs[i].Artist, songs[i].Album, songs[i].Audio.Milliseconds, "x")
                { AlbumArtist = songs[i].GroupArtist, Track = songs[i].Track });
        }
        return new SendOutcome(songs.Select(_ => true).ToList(), [], null);
    }

    public List<PhoneEdit> Edits { get; } = [];
    /// <summary>Called before each edit with its index; an exception stops there, as on the real phone.</summary>
    public Action<int>? OnEdit { get; set; }

    public EditOutcome Edit(IReadOnlyList<PhoneEdit> edits, Action<int> progress, CancellationToken stop)
    {
        int saved = 0;
        try
        {
            foreach (PhoneEdit edit in edits)
            {
                if (stop.IsCancellationRequested) break;
                progress(saved);
                OnEdit?.Invoke(saved);
                Edits.Add(edit);
                int at = Songs.FindIndex(s => s.Id == edit.Song.Id);
                PhoneSong old = Songs[at];
                PhoneSong song = old with { Title = edit.Change.Title ?? old.Title, Genre = edit.Change.Genre ?? old.Genre, Year = edit.Change.Year ?? old.Year, Track = edit.Change.Track ?? old.Track };
                Songs[at] = edit.Change.Group is { } g ? song with { Artist = g.Artist, Album = g.Album, AlbumArtist = g.AlbumArtist } : song;
                saved++;
            }
            return new EditOutcome(saved, null);
        }
        catch (Exception ex) { return new EditOutcome(saved, ex); }
    }

    /// <summary>Called before each group with the number deleted so far.</summary>
    public Action<int>? OnDelete { get; set; }

    public DeleteOutcome Delete(IReadOnlyList<PhoneSong> songs, Action<int> progress, CancellationToken stop)
    {
        var deleted = new List<PhoneSong>();
        try
        {
            foreach (PhoneSong[] group in songs.Chunk(IPhoneClient.DeleteGroup))
            {
                if (stop.IsCancellationRequested) break;
                progress(deleted.Count);
                OnDelete?.Invoke(deleted.Count);
                Songs.RemoveAll(s => group.Any(g => g.Id == s.Id));
                deleted.AddRange(group);
            }
            return new DeleteOutcome(deleted, null);
        }
        catch (Exception ex) { return new DeleteOutcome(deleted, ex); }
    }
}

public class TransferTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("MeloPixTests").FullName;
    private readonly FakePhone _phone = new();

    public void Dispose() => Directory.Delete(_folder, true);

    private sealed class Ignore : IProgress<TransferProgress>
    {
        public double Last;
        public void Report(TransferProgress value)
        {
            Assert.InRange(value.Fraction, Last, 1);
            Last = value.Fraction;
        }
    }

    private SongInfo Song(string title) => TagService.Read(TagTests.MakeMp3(_folder, $"{title}.mp3")) with { Title = title, Artist = "A" };

    [Fact]
    public void Duplicates_and_broken_files_do_not_stop_the_rest()
    {
        _phone.Songs.Add(new PhoneSong(1, "มีแล้ว", "a", "", 11_500, "x"));
        _phone.Songs.Add(new PhoneSong(2, "คนละเวอร์ชัน", "A", "", 60_000, "x"));
        SongInfo gone = Song("หาย");
        File.Delete(gone.Path);
        var progress = new Ignore();
        SongInfo[] songs = [Song("มีแล้ว"), Song("คนละเวอร์ชัน"), gone, Song("ใหม่"), Song("ใหม่ ")];
        TransferReport report = new TransferService(_phone).Send(songs, progress);
        Assert.Equal([SongResult.Duplicate, SongResult.Sent, SongResult.Failed, SongResult.Sent, SongResult.Duplicate], report.Songs.Select(s => s.Result));
        Assert.Equal(1, progress.Last, 1);
        Assert.False(File.Exists(_phone.Sends[0][0].Path)); // temporary copies are removed
    }

    [Theory]
    [InlineData("PiXXiE - เกินต้าน", "", "เกินต้าน", "PiXXiE", true)]
    [InlineData("เกินต้าน", "PiXXiE", "PiXXiE - เกินต้าน", "PiXXiE", true)]
    [InlineData("ILLIT - Magnetic", "", "ILLIT - Magnetic", "ไม่ทราบศิลปิน", true)]
    [InlineData("4EVE - Magnetic", "", "Magnetic", "ILLIT", false)]
    [InlineData("Love - Live", "A", "Live", "A", false)]
    [InlineData("เกินต้าน", "", "เกินต้าน", "PiXXiE", false)]
    public void Artist_written_in_the_title_still_counts_as_the_same_song(string onPhone, string phoneArtist, string title, string artist, bool same)
    {
        var known = new DuplicateFinder([new PhoneSong(1, onPhone, phoneArtist, "", 186_000, "x")]);
        Assert.Equal(same, known.Contains(title, artist, TimeSpan.FromSeconds(186)));
    }

    [Fact]
    public void Full_phone_is_refused_before_sending()
    {
        _phone.Free = 100;
        Assert.Throws<NotEnoughSpaceException>(() => new TransferService(_phone).Send([Song("a")], new Ignore()));
        Assert.Empty(_phone.Sends);
    }

    [Fact]
    public void Interrupted_send_reports_only_what_arrived_and_stops()
    {
        SongInfo[] songs = Enumerable.Range(0, TransferService.GroupSize + 5).Select(i => Song("s" + i)).ToArray();
        var cable = new PhoneException(PhoneProblem.Disconnected, "gone");
        _phone.OnSend = _ => new SendOutcome(Enumerable.Range(0, TransferService.GroupSize).Select(i => i < 3).ToList(), [], cable);
        TransferReport report = new TransferService(_phone).Send(songs, new Ignore());
        Assert.Single(_phone.Sends);
        Assert.Equal(3, report.Songs.Count(s => s.Result == SongResult.Sent));
        Assert.All(report.Songs.Skip(3), s => Assert.Same(cable, s.Error));
    }

    [Fact]
    public void Stopping_finishes_the_group_and_leaves_the_rest_untouched()
    {
        SongInfo[] songs = Enumerable.Range(0, TransferService.GroupSize * 2 + 5).Select(i => Song("s" + i)).ToArray();
        using var stop = new CancellationTokenSource();
        _phone.OnSend = _ => { stop.Cancel(); return null; };
        TransferReport report = new TransferService(_phone).Send(songs, new Ignore(), stop.Token);
        Assert.Single(_phone.Sends);
        Assert.Equal(TransferService.GroupSize, _phone.Songs.Count);
        Assert.All(report.Songs.Take(TransferService.GroupSize), s => Assert.Equal(SongResult.Sent, s.Result));
        Assert.All(report.Songs.Skip(TransferService.GroupSize), s => Assert.Equal(SongResult.Stopped, s.Result));
    }

    [Fact]
    public void Stopping_before_the_first_group_sends_nothing()
    {
        TransferReport report = new TransferService(_phone).Send([Song("a"), Song("b")], new Ignore(), new CancellationToken(true));
        Assert.Empty(_phone.Sends);
        Assert.All(report.Songs, s => Assert.Equal(SongResult.Stopped, s.Result));
    }

    [Fact]
    public void Lost_songs_stop_the_next_group()
    {
        SongInfo[] songs = Enumerable.Range(0, TransferService.GroupSize + 1).Select(i => Song("s" + i)).ToArray();
        _phone.OnSend = _ => new SendOutcome(Enumerable.Repeat(true, TransferService.GroupSize).ToList(), [new PhoneSong(9, "old", "", "", 1, "x")], null);
        TransferReport report = new TransferService(_phone).Send(songs, new Ignore());
        Assert.Single(_phone.Sends);
        Assert.Equal("old", Assert.Single(report.LostSongs).Title);
        Assert.Equal(SongResult.Failed, report.Songs[^1].Result);
    }
}
