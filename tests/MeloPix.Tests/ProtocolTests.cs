using Claunia.PropertyList;
using MeloPix.Services;

namespace MeloPix.Tests;

public class ProtocolTests
{
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    [Fact]
    public void Signature_matches_the_reference_vectors()
    {
        var vectors = (NSArray)PropertyListParser.Parse(File.ReadAllBytes(Fixture("grappa-fixed-vectors.plist")));
        Assert.Equal(4, vectors.Count);
        foreach (NSDictionary vector in vectors.Cast<NSDictionary>())
        {
            byte[] Data(string key) => ((NSData)vector[key]).Bytes;
            Assert.Equal(Data("request"), OperationSigner.HostRequest);
            Assert.Equal(Data("sidecar"), new OperationSigner(Data("reply")).Sign(Data("operation")));
        }
    }

    [Theory]
    [InlineData(82, 0x40)]
    [InlineData(83, 0x41)]
    public void Unknown_handshake_is_refused(int length, byte mode)
    {
        byte[] reply = new byte[length];
        reply[0] = reply[1] = 1;
        reply[18] = mode;
        Assert.Throws<PhoneException>(() => new OperationSigner(reply));
    }

    [Fact]
    public void Library_id_combines_both_parts_of_the_prefs()
    {
        byte[] prefs = new byte[1232];
        "frpd"u8.CopyTo(prefs);
        prefs[8] = 1;
        BitConverter.GetBytes(0x0102030405060708UL).CopyTo(prefs, 12);
        BitConverter.GetBytes(0x8070605040302010UL).CopyTo(prefs, 20);
        Assert.Equal("8172635445362718", PhoneLibrary.ReadLibraryId(prefs));
    }

    [Fact]
    public void Operation_file_keeps_the_library_and_reuses_albums()
    {
        var library = new PhoneLibrary
        {
            Anchor = 7, DatabaseId = 11, PrimaryContainerId = -22, LibraryId = "0123456789ABCDEF", Songs = [],
            UsedIds = new HashSet<long> { 11, -22, -5000 },
            Albums = new Dictionary<(string, string), long> { [("ศิลปิน", "อัลบั้ม")] = -5000 },
            Artists = new Dictionary<string, long>(),
        };
        var audio = new Mp3Audio(301, 44100, 2, 128, 441_216);
        OutgoingSong[] songs =
        [
            new("a.mp3", "หนึ่ง", "ศิลปิน", "อัลบั้ม", audio) { Track = 1 },
            new("b.mp3", "สอง", "ศิลปิน", "อัลบั้ม", audio) { Track = 2 },
        ];
        (byte[] bytes, IReadOnlyList<long> ids) = OperationFile.AddSongs(library, songs);

        var file = (NSDictionary)PropertyListParser.Parse(bytes);
        var operations = ((NSArray)file["operations"]).Cast<NSDictionary>().ToList();
        Assert.Equal(8, ((NSNumber)file["revision"]).ToLong());
        Assert.Equal(["update_db_info", "insert_track", "insert_track"], operations.Select(o => o["operation"].ToString()));
        Assert.Equal(11, ((NSNumber)operations[0]["pid"]).ToLong());
        Assert.Equal(-22, ((NSNumber)((NSDictionary)operations[0]["db_info"])["primary_container_pid"]).ToLong());
        var first = (NSDictionary)operations[1]["item"];
        var second = (NSDictionary)operations[2]["item"];
        Assert.Equal("หนึ่ง", first["title"].ToString());
        Assert.Equal(-5000, ((NSNumber)first["album_pid"]).ToLong());
        Assert.Equal(((NSNumber)first["artist_pid"]).ToLong(), ((NSNumber)second["artist_pid"]).ToLong());
        Assert.Equal(10004, ((NSNumber)first["total_time_ms"]).ToLong());
        Assert.Equal(ids, operations.Skip(1).Select(o => ((NSNumber)o["pid"]).ToLong()));
        Assert.Equal(2, ids.Distinct().Count());
        Assert.DoesNotContain(ids, library.UsedIds.Contains);
    }

    [Theory]
    [InlineData("tone-mpeg2.mp3", 302, 22050, 1)]
    [InlineData("tone-mp3-vbr.mp3", 301, 44100, 2)]
    public void Mp3_audio_is_read_from_its_frames(string name, int format, int rate, int channels)
    {
        Mp3Audio audio = Mp3Audio.Read(Fixture(name));
        Assert.Equal((format, rate, channels), (audio.FormatCode, audio.SampleRate, audio.Channels));
        Assert.InRange(audio.Milliseconds, 200, 420);
    }

    [Fact]
    public void Other_files_are_not_mp3() =>
        Assert.Throws<InvalidDataException>(() => Mp3Audio.Read(Fixture("grappa-fixed-vectors.plist")));

    private static readonly PhoneLibrary Library = new()
    {
        Anchor = 7, DatabaseId = 11, PrimaryContainerId = -22, LibraryId = "0123456789ABCDEF",
        Songs =
        [
            new PhoneSong(100, "ไม่มีศิลปิน", "", "", 1, "a") { CanChangeGroup = true },
            new PhoneSong(101, "ร่วมศิลปิน", "PiXXiE", "", 1, "b") { CanChangeGroup = false },
        ],
        UsedIds = new HashSet<long> { 11, -22, -5000, -6000 },
        Albums = new Dictionary<(string, string), long> { [("PiXXiE", "มีอยู่")] = -5000 },
        Artists = new Dictionary<string, long> { ["PiXXiE"] = -6000 },
    };

    private static NSDictionary EditedItem(long id, SongEdit edit)
    {
        var file = (NSDictionary)PropertyListParser.Parse(OperationFile.EditSong(Library, id, edit));
        var operations = ((NSArray)file["operations"]).Cast<NSDictionary>().ToList();
        Assert.Equal(["update_db_info", "update_track"], operations.Select(o => o["operation"].ToString()));
        Assert.Equal(id, ((NSNumber)operations[1]["pid"]).ToLong());
        return (NSDictionary)operations[1]["item"];
    }

    [Fact]
    public void Editing_the_title_sends_nothing_else() =>
        Assert.Equal(["sort_name", "title"], EditedItem(101, new SongEdit { Title = "ใหม่" }).Keys.Order());

    [Fact]
    public void Editing_the_artist_sends_the_whole_group_and_reuses_what_the_phone_has()
    {
        NSDictionary known = EditedItem(100, new SongEdit { Group = new("PiXXiE", "มีอยู่", "PiXXiE") });
        Assert.Equal(["album", "album_artist", "album_pid", "artist", "artist_pid", "sort_album", "sort_album_artist", "sort_artist"], known.Keys.Order());
        Assert.Equal(-6000, ((NSNumber)known["artist_pid"]).ToLong());
        Assert.Equal(-5000, ((NSNumber)known["album_pid"]).ToLong());

        NSDictionary fresh = EditedItem(100, new SongEdit { Group = new("ใหม่", "ใหม่", "ใหม่") });
        long[] ids = [((NSNumber)fresh["artist_pid"]).ToLong(), ((NSNumber)fresh["album_pid"]).ToLong()];
        Assert.NotEqual(ids[0], ids[1]);
        Assert.DoesNotContain(ids, Library.UsedIds.Contains);
    }

    [Fact]
    public void Changing_only_the_album_never_mentions_the_artist()
    {
        PhoneLibrary library = WithSongs(new PhoneSong(101, "ร่วมศิลปิน", "PiXXiE", " ", 1, "b") { AlbumArtist = "PiXXiE", CanChangeGroup = false });
        var file = (NSDictionary)PropertyListParser.Parse(OperationFile.EditSong(library, 101, new SongEdit { Group = new("PiXXiE", "มีอยู่", "PiXXiE") }));
        var item = (NSDictionary)((NSArray)file["operations"]).Cast<NSDictionary>().Last()["item"];
        Assert.Equal(["album", "album_pid", "sort_album"], item.Keys.Order());
        Assert.Equal(-5000, ((NSNumber)item["album_pid"]).ToLong());
    }

    [Fact]
    public void Check_after_an_edit_finds_changes_to_anything_else()
    {
        PhoneSong a = new(1, "a", "", "", 1, "a"), b = new(2, "b", "X", "", 1, "b");
        PhoneLibrary before = WithSongs(a, b);
        Assert.Empty(EditCheck.Unexpected(before, WithSongs(a with { Artist = "Y" }, b with { CanChangeGroup = true }), 1));
        Assert.Equal(["b"], EditCheck.Unexpected(before, WithSongs(a, b with { Genre = "Pop" }), 1));
        Assert.True(EditCheck.IsApplied(a with { Genre = "Pop", Year = 2024 }, new SongEdit { Genre = "Pop", Year = 2024 }));
        Assert.False(EditCheck.IsApplied(a with { Genre = "Pop" }, new SongEdit { Genre = "Pop", Year = 2024 }));
        Assert.Equal(["b"], EditCheck.Unexpected(before, WithSongs(a, b with { Artist = "Y" }), 1));
        Assert.Equal(["b"], EditCheck.Unexpected(before, WithSongs(a), 1));
        Assert.Equal(["a"], EditCheck.Unexpected(before, WithSongs(b), 1));
        Assert.Equal(["PiXXiE"], EditCheck.Unexpected(before, WithSongs([a, b], artistId: -7), 1));
    }

    [Fact]
    public void Deleting_names_only_the_chosen_songs()
    {
        var file = (NSDictionary)PropertyListParser.Parse(OperationFile.DeleteSongs(Library, [101]));
        var operations = ((NSArray)file["operations"]).Cast<NSDictionary>().ToList();
        Assert.Equal(8, ((NSNumber)file["revision"]).ToLong());
        Assert.Equal(["update_db_info", "delete_track"], operations.Select(o => o["operation"].ToString()));
        Assert.Equal(["operation", "pid"], operations[1].Keys.Order());
        Assert.Equal(101, ((NSNumber)operations[1]["pid"]).ToLong());
    }

    [Fact]
    public void Songs_that_can_not_be_named_exactly_are_not_deleted()
    {
        Assert.Throws<PhoneException>(() => OperationFile.DeleteSongs(Library, [999]));
        Assert.Throws<ArgumentException>(() => OperationFile.DeleteSongs(Library, []));
        Assert.Throws<ArgumentException>(() => OperationFile.DeleteSongs(Library, [101, 101]));
        PhoneLibrary bought = WithSongs(new PhoneSong(5, "bought", "X", "", 1, "a") { IsSynced = false });
        Assert.Equal(PhoneProblem.NotSynced, Assert.Throws<PhoneException>(() => OperationFile.DeleteSongs(bought, [5])).Problem);
        Assert.Equal(PhoneProblem.NotSynced, Assert.Throws<PhoneException>(() => OperationFile.EditSong(bought, 5, new SongEdit { Title = "x" })).Problem);
    }

    [Fact]
    public void Check_after_a_deletion_finds_other_lost_or_changed_songs()
    {
        PhoneSong a = new(1, "a", "", "", 1, "a"), b = new(2, "b", "X", "", 1, "b"), c = new(3, "c", "X", "", 1, "c");
        PhoneLibrary before = WithSongs(a, b, c);
        Assert.Empty(EditCheck.Unexpected(before, WithSongs(b with { CanChangeGroup = true }, c), new HashSet<long> { 1 }));
        Assert.Empty(EditCheck.Unexpected(before, before, new HashSet<long> { 1 }));
        Assert.Equal(["b"], EditCheck.Unexpected(before, WithSongs(c), new HashSet<long> { 1 }));
        Assert.Equal(["c"], EditCheck.Unexpected(before, WithSongs(b, c with { Album = "?" }), new HashSet<long> { 1 }));
    }

    private static PhoneLibrary WithSongs(params PhoneSong[] songs) => WithSongs(songs, -6000);
    private static PhoneLibrary WithSongs(PhoneSong[] songs, long artistId) => new()
    {
        Anchor = 7, DatabaseId = 11, PrimaryContainerId = -22, LibraryId = "0123456789ABCDEF", Songs = songs, UsedIds = Library.UsedIds,
        Albums = Library.Albums, Artists = new Dictionary<string, long> { ["PiXXiE"] = artistId },
    };

    [Fact]
    public void Edits_that_would_reach_other_songs_are_refused()
    {
        Assert.Throws<PhoneException>(() => OperationFile.EditSong(Library, 101, new SongEdit { Group = new("X", "X", "X") }));
        Assert.Throws<PhoneException>(() => OperationFile.EditSong(Library, 100, new SongEdit { Group = new("PIXXIE", "X", "X") }));
        Assert.Throws<PhoneException>(() => OperationFile.EditSong(Library, 100, new SongEdit { Group = new("PiXXiE", "มีอยู", "PiXXiE") }));
        Assert.Throws<PhoneException>(() => OperationFile.EditSong(Library, 999, new SongEdit { Title = "X" }));
        Assert.Throws<ArgumentException>(() => OperationFile.EditSong(Library, 100, new SongEdit { Title = " " }));
        Assert.Throws<ArgumentException>(() => OperationFile.EditSong(Library, 100, new SongEdit()));
    }
}
