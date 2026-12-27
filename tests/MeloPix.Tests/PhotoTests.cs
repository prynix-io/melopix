using MeloPix.Services;
using Microsoft.Data.Sqlite;

namespace MeloPix.Tests;

public sealed class PhotoTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("MeloPixTests").FullName;
    private readonly FakePhotos _phone = new();

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private sealed class FakePhotos : IPhotoSource
    {
        public Dictionary<string, byte[]> Files { get; } = [];
        public string? BreaksAt { get; set; }
        public Action<string>? Reading { get; set; }
        public List<string> Read { get; } = [];

        public long? FindSize(string path) => Files.TryGetValue(path, out byte[]? file) ? file.Length : null;
        public IReadOnlyList<string> Names(string folder) => Files.Keys.Where(f => f.StartsWith(folder + "/")).Select(f => f[(folder.Length + 1)..]).ToList();

        void IPhotoSource.Read(string path, Stream output, CancellationToken stop, Action<long>? read)
        {
            Read.Add(path);
            Reading?.Invoke(path);
            byte[] file = Files[path];
            output.Write(file, 0, file.Length / 2);
            read?.Invoke(file.Length / 2);
            stop.ThrowIfCancellationRequested();
            if (BreaksAt == path) throw new PhoneException(PhoneProblem.Disconnected, "cable");
            output.Write(file, file.Length / 2, file.Length - file.Length / 2);
            read?.Invoke(file.Length);
        }
    }

    private static readonly DateTimeOffset Noon = new(2026, 12, 5, 12, 0, 0, TimeSpan.FromHours(7));

    private PhonePhoto Photo(string name, string path, DateTimeOffset? taken = null, string content = "picture")
    {
        _phone.Files[path] = System.Text.Encoding.UTF8.GetBytes(content);
        return new PhonePhoto(path, name, path, taken ?? Noon, content.Length);
    }

    private CopyOutcome Copy(params PhonePhoto[] photos) => new PhotoCopier(_phone).Copy(photos, _folder);
    private string[] OnPc() => Directory.GetFiles(_folder, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(_folder, f).Replace('\\', '/')).Order(StringComparer.Ordinal).ToArray();

    // ---- Names ----

    [Fact]
    public void Folders_follow_the_album_or_the_month_where_the_photo_was_taken()
    {
        // Still November in UTC.
        var taken = new DateTimeOffset(2026, 12, 1, 3, 0, 0, TimeSpan.FromHours(7));
        PhonePhoto photo = Photo("IMG_1.HEIC", "/DCIM/100APPLE/IMG_1.HEIC", taken);
        Assert.Equal("202612__", PhotoNames.Folder(photo));
        Assert.Equal("201808__", PhotoNames.Folder(photo with { IsSynced = true, Album = "201808__" }));
    }

    [Theory]
    [InlineData("..", "_")]
    [InlineData(@"..\..\x", ".._.._x")]
    [InlineData("a:b?", "a_b_")]
    [InlineData("CON", "_CON")]
    [InlineData("trip. ", "trip")]
    [InlineData("ทะเล 2018", "ทะเล 2018")]
    public void Names_from_the_phone_are_made_safe(string name, string safe) => Assert.Equal(safe, PhotoNames.Safe(name));

    [Theory]
    [InlineData("IMG_5.HEIC", "/x/IMG_0002.JPG", ".JPG")]
    [InlineData("IMG_5.jpeg", "/x/IMG_0002.JPG", ".jpeg")]
    [InlineData("IMG_5", "/x/IMG_0002.PNG", ".PNG")]
    public void The_ending_fits_the_file(string name, string path, string ending) =>
        Assert.Equal(ending, PhotoNames.Extension(new PhonePhoto("1", name, path, Noon, 1)));

    // ---- Copying ----

    [Fact]
    public void A_photo_keeps_its_first_name_content_and_time()
    {
        CopyOutcome done = Copy(Photo("DSC_77.JPG", "/PhotoData/Sync/100SYNCD/IMG_0002.JPG") with { IsSynced = true, Album = "201808__" });
        Assert.Equal((1, 0, null), (done.Copied, done.Skipped, done.Error));
        Assert.Equal(["201808__/DSC_77.JPG"], OnPc());
        string file = Path.Combine(_folder, "201808__", "DSC_77.JPG");
        Assert.Equal("picture", File.ReadAllText(file));
        Assert.Equal(Noon.UtcDateTime, File.GetLastWriteTimeUtc(file));
    }

    [Fact]
    public void Live_photos_are_copied_as_shown_and_stay_together_under_one_number()
    {
        PhonePhoto Live(string number, DateTimeOffset taken)
        {
            _phone.Files[$"/DCIM/{number}/IMG_1.MOV"] = [1, 2];
            _phone.Files[$"/PhotoData/Mutations/DCIM/{number}/IMG_1/Adjustments/FullSizeRender.heic"] = [3];
            _phone.Files[$"/PhotoData/Mutations/DCIM/{number}/IMG_1/Adjustments/FullSizeRender.mov"] = [5, 5, 5];
            _phone.Files[$"/PhotoData/Mutations/DCIM/{number}/IMG_1/Adjustments/Adjustments.plist"] = [4];
            return Photo("IMG_1.HEIC", $"/DCIM/{number}/IMG_1.HEIC", taken) with { IsLive = true, MayBeEdited = true };
        }
        PhonePhoto[] photos = [Live("100APPLE", Noon), Live("101APPLE", Noon.AddHours(1))];
        _phone.Files["/PhotoData/Mutations/DCIM/101APPLE/IMG_1/Adjustments/FullSizeRender.heic"] = [7];
        _phone.Files["/PhotoData/Mutations/DCIM/101APPLE/IMG_1/Adjustments/FullSizeRender.mov"] = [8, 8, 8];
        _phone.Files["/DCIM/101APPLE/IMG_1.HEIC"] = "another"u8.ToArray();
        _phone.Files["/DCIM/101APPLE/IMG_1.MOV"] = [9, 9];
        Assert.Equal(4, Copy(photos).Files);
        string[] shown = ["202612__/IMG_1 (2).HEIC", "202612__/IMG_1 (2).MOV", "202612__/IMG_1.HEIC", "202612__/IMG_1.MOV"];
        Assert.Equal(shown, OnPc());
        Assert.Equal([3], File.ReadAllBytes(Path.Combine(_folder, "202612__", "IMG_1.HEIC")));
        Assert.Equal([5, 5, 5], File.ReadAllBytes(Path.Combine(_folder, "202612__", "IMG_1.MOV")));
        Assert.Equal(2, Copy(photos).Skipped);

        // Asking for the originals later only adds them.
        CopyOutcome more = new PhotoCopier(_phone, keepOriginals: true).Copy(photos, _folder);
        Assert.Equal((2, 4, null), (more.Copied, more.Files, more.Error));
        Assert.Equal("picture", File.ReadAllText(Path.Combine(_folder, "202612__", "IMG_1_original.HEIC")));
        Assert.Equal([9, 9], File.ReadAllBytes(Path.Combine(_folder, "202612__", "IMG_1 (2)_original.MOV")));
        Assert.Equal(8, OnPc().Length);
        Assert.Equal(2, new PhotoCopier(_phone, keepOriginals: true).Copy(photos, _folder).Skipped);
        Assert.Equal(2, Copy(photos).Skipped);
    }

    [Fact]
    public void The_still_picture_of_an_edited_video_is_left_out()
    {
        _phone.Files["/PhotoData/Mutations/DCIM/100APPLE/IMG_9/Adjustments/FullSizeRender.jpg"] = [3];
        _phone.Files["/PhotoData/Mutations/DCIM/100APPLE/IMG_9/Adjustments/FullSizeRender.mov"] = [4];
        Copy(Photo("IMG_9.MOV", "/DCIM/100APPLE/IMG_9.MOV") with { IsVideo = true, MayBeEdited = true });
        Assert.Equal(["202612__/IMG_9.MOV"], OnPc());
        Assert.Equal([4], File.ReadAllBytes(Path.Combine(_folder, "202612__", "IMG_9.MOV")));
    }

    [Fact]
    public void An_edited_screenshot_gets_the_ending_of_its_edit_and_an_unfinished_edit_gives_the_original()
    {
        _phone.Files["/PhotoData/Mutations/DCIM/100APPLE/IMG_3/Adjustments/FullSizeRender.jpg"] = [3];
        _phone.Files["/PhotoData/Mutations/DCIM/100APPLE/IMG_4/Adjustments/Adjustments.plist"] = [3];
        Copy(Photo("IMG_3.PNG", "/DCIM/100APPLE/IMG_3.PNG") with { MayBeEdited = true }, Photo("IMG_4.HEIC", "/DCIM/100APPLE/IMG_4.HEIC") with { MayBeEdited = true });
        Assert.Equal(["202612__/IMG_3.JPG", "202612__/IMG_4.HEIC"], OnPc());
        Assert.Equal("picture", File.ReadAllText(Path.Combine(_folder, "202612__", "IMG_4.HEIC")));
    }

    [Fact]
    public void Nothing_on_the_pc_is_overwritten_and_nothing_is_copied_twice()
    {
        Directory.CreateDirectory(Path.Combine(_folder, "202612__"));
        string mine = Path.Combine(_folder, "202612__", "IMG_1.JPG");
        File.WriteAllText(mine, "my own");
        PhonePhoto photo = Photo("IMG_1.JPG", "/DCIM/100APPLE/IMG_1.JPG");
        Assert.Equal(1, Copy(photo).Copied);
        Assert.Equal((0, 1), (Copy(photo).Copied, Copy(photo).Skipped));
        Assert.Equal("my own", File.ReadAllText(mine));
        Assert.Equal(["202612__/IMG_1 (2).JPG", "202612__/IMG_1.JPG"], OnPc());
    }

    [Fact]
    public void A_cut_cable_leaves_no_half_photo_and_the_next_run_finishes()
    {
        PhonePhoto a = Photo("A.JPG", "/DCIM/A.JPG"), b = Photo("B.HEIC", "/DCIM/B.HEIC", content: "another") with { IsLive = true };
        _phone.Files["/DCIM/B.MOV"] = [1, 2, 3];
        _phone.BreaksAt = "/DCIM/B.MOV";
        CopyOutcome cut = Copy(a, b);
        Assert.Equal(PhoneProblem.Disconnected, Assert.IsType<PhoneException>(cut.Error).Problem);
        Assert.Equal((1, 0), (cut.Copied, cut.Skipped));
        Assert.Equal(["202612__/A.JPG", "202612__/B.HEIC"], OnPc());

        _phone.BreaksAt = null;
        _phone.Read.Clear();
        CopyOutcome rest = Copy(a, b);
        Assert.Equal((1, 1, null), (rest.Copied, rest.Skipped, rest.Error));
        Assert.Equal(["/DCIM/B.MOV"], _phone.Read);
    }

    [Fact]
    public void Stopping_ends_within_a_file_without_an_error()
    {
        using var stop = new CancellationTokenSource();
        PhonePhoto a = Photo("A.JPG", "/DCIM/A.JPG"), b = Photo("B.JPG", "/DCIM/B.JPG", content: "another");
        _phone.Reading = path => { if (path == b.PhonePath) stop.Cancel(); };
        CopyOutcome done = new PhotoCopier(_phone).Copy([a, b], _folder, stop: stop.Token);
        Assert.Equal((1, null), (done.Copied, done.Error));
        Assert.Equal(["202612__/A.JPG"], OnPc());
    }

    [Fact]
    public void Photos_that_only_iCloud_has_are_reported_and_the_rest_is_copied()
    {
        var cloud = new PhonePhoto("1", "C.JPG", "/DCIM/C.JPG", Noon, 5);
        CopyOutcome done = Copy(cloud, Photo("A.JPG", "/DCIM/A.JPG"));
        Assert.Equal([cloud], done.Missing);
        Assert.Equal(1, done.Copied);
    }

    [Fact]
    public void A_full_drive_stops_before_writing()
    {
        CopyOutcome done = new PhotoCopier(_phone, freeBytes: _ => 3).Copy([Photo("A.JPG", "/DCIM/A.JPG")], _folder);
        Assert.StartsWith("Not enough space on this PC", Messages.Describe(Assert.IsType<PcFullException>(done.Error)));
        Assert.Empty(OnPc());
    }

    [Fact]
    public void The_same_photo_under_another_name_is_not_copied_again()
    {
        PhonePhoto first = Photo("IMG_1.JPG", "/DCIM/100APPLE/IMG_1.JPG");
        Copy(first);
        // Went to the phone again: a new name, and here also a new date and folder.
        PhonePhoto again = Photo("IMG_1148.JPG", "/DCIM/111APPLE/IMG_1148.JPG", Noon.AddMonths(2));
        CopyOutcome done = Copy(first, again);
        Assert.Equal((0, 2, null), (done.Copied, done.Skipped, done.Error));
        Assert.Equal(["202612__/IMG_1.JPG"], OnPc());
    }

    [Fact]
    public void Two_names_for_one_photo_on_the_phone_become_one_file_and_equal_sizes_alone_do_not()
    {
        CopyOutcome done = Copy(Photo("A.JPG", "/DCIM/A.JPG"), Photo("B.JPG", "/DCIM/B.JPG"), Photo("C.JPG", "/DCIM/C.JPG", content: "pictura"));
        Assert.Equal((2, 1), (done.Copied, done.Skipped));
        Assert.Equal(["202612__/A.JPG", "202612__/C.JPG"], OnPc());
    }

    [Fact]
    public void Everything_copied_again_month_after_month_adds_only_what_is_new()
    {
        // On the PC, moved and renamed since it was sent. The phone's copy has a date added and so another size.
        Directory.CreateDirectory(Path.Combine(_folder, "Old trips", "2012"));
        string old = Path.Combine(_folder, "Old trips", "2012", "Beach.jpg");
        File.WriteAllText(old, "without date");
        File.SetLastWriteTimeUtc(old, Noon.AddYears(-9).UtcDateTime);
        PhonePhoto sent = Photo("DSC_9.JPG", "/DCIM/111APPLE/IMG_1148.JPG", Noon.AddYears(-9), content: "with a date added") with { SentFrom = new(12, Noon.AddYears(-9)) };
        PhonePhoto own = Photo("IMG_1.JPG", "/DCIM/100APPLE/IMG_1.JPG");
        CopyOutcome first = Copy(sent, own);
        Assert.Equal((1, 1), (first.Copied, first.Skipped));
        string[] before = OnPc();
        Assert.Equal(2, before.Length);
        for (int month = 1; month <= 3; month++) Assert.Equal((0, 2), (Copy(sent, own).Copied, Copy(sent, own).Skipped));
        Assert.Equal(before, OnPc());

        PhonePhoto fresh = Photo("IMG_2.JPG", "/DCIM/100APPLE/IMG_2.JPG", Noon.AddMonths(1), content: "a new one");
        CopyOutcome next = Copy(sent, own, fresh);
        Assert.Equal((1, 2), (next.Copied, next.Skipped));

        // Edited on the phone after it was sent: that version is not on the PC yet.
        _phone.Files["/PhotoData/Mutations/DCIM/111APPLE/IMG_1148/Adjustments/FullSizeRender.jpg"] = [1, 2, 3];
        Assert.Equal(1, Copy(sent with { MayBeEdited = true }, own, fresh).Copied);
        Assert.Equal(0, Copy(sent with { MayBeEdited = true }, own, fresh).Copied);
    }

    // ---- Database ----

    private string Database(int album, int asset, string extra = "")
    {
        string path = Path.Combine(_folder, "Photos.sqlite");
        using var db = new SqliteConnection($"Data Source={path};Pooling=False");
        db.Open();
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = $"""
            CREATE TABLE Z_PRIMARYKEY (Z_ENT INTEGER, Z_NAME TEXT);
            INSERT INTO Z_PRIMARYKEY VALUES ({asset}, 'Asset'), ({album - 1}, 'GenericAlbum'), ({album}, 'Album');
            CREATE TABLE ZASSET (Z_PK INTEGER PRIMARY KEY, ZUUID TEXT, ZDIRECTORY TEXT, ZFILENAME TEXT, ZDATECREATED REAL, ZKIND INTEGER, ZKINDSUBTYPE INTEGER,
                ZADJUSTMENTSSTATE INTEGER, ZSAVEDASSETTYPE INTEGER, ZTRASHEDSTATE INTEGER, ZHIDDEN INTEGER, ZVISIBILITYSTATE INTEGER, ZADDEDDATE REAL);
            CREATE TABLE ZADDITIONALASSETATTRIBUTES (ZASSET INTEGER, ZORIGINALFILENAME TEXT, ZTIMEZONEOFFSET INTEGER, ZORIGINALFILESIZE INTEGER);
            CREATE TABLE ZGENERICALBUM (Z_PK INTEGER PRIMARY KEY, ZKIND INTEGER, ZTITLE TEXT, ZTRASHEDSTATE INTEGER);
            CREATE TABLE Z_{album}ASSETS (Z_{album}ALBUMS INTEGER, Z_{asset}ASSETS INTEGER);
            INSERT INTO ZASSET VALUES
                (1, 'a', 'PhotoData/Sync/100SYNCD', 'IMG_0002.JPG', 100, 0, 0, 0, 256, 0, 0, 0, 90000),
                (2, 'b', 'DCIM/100APPLE', 'IMG_0007.HEIC', 86400, 0, 2, 3, 3, 0, 0, 0, 90000),
                (3, 'c', 'DCIM/100APPLE', 'IMG_0008.MOV', 86500, 1, 0, 0, 3, 0, 0, 0, 90000),
                (4, 'deleted', 'DCIM/100APPLE', 'IMG_0009.JPG', 1, 0, 0, 0, 3, 1, 0, 0, 90000),
                (5, 'hidden', 'DCIM/100APPLE', 'IMG_0010.JPG', 1, 0, 0, 0, 3, 0, 1, 0, 90000),
                (6, 'burst', 'DCIM/100APPLE', 'IMG_0011.JPG', 1, 0, 0, 0, 3, 0, 0, 2, 90000);
            INSERT INTO ZADDITIONALASSETATTRIBUTES VALUES (1, 'DSC_1.JPG', 25200, 11), (2, 'IMG_7.HEIC', 25200, 22);
            INSERT INTO ZGENERICALBUM VALUES (1, 2, 'My favourites', 0), (2, 1550, '201808__', 0);
            INSERT INTO Z_{album}ASSETS VALUES (1, 1), (2, 1), (1, 2);
            {extra}
            """;
        command.ExecuteNonQuery();
        return path;
    }

    [Theory]
    [InlineData(35, 3)]
    [InlineData(28, 4)]
    public void The_database_is_read_whatever_its_tables_are_numbered(int album, int asset)
    {
        IReadOnlyList<PhonePhoto> photos = PhotoLibrary.Parse(Database(album, asset));
        Assert.Equal(["a", "b", "c"], photos.Select(p => p.Id));
        Assert.Equal(("DSC_1.JPG", "/PhotoData/Sync/100SYNCD/IMG_0002.JPG", "201808__", true, 11L), (photos[0].Name, photos[0].PhonePath, photos[0].Album, photos[0].IsSynced, photos[0].Size));
        Assert.Equal(new DateTimeOffset(2001, 1, 2, 7, 0, 0, TimeSpan.FromHours(7)), photos[1].Taken);
        Assert.Equal(TimeSpan.FromHours(7), photos[1].Taken.Offset);
        Assert.True(photos[1] is { IsLive: true, MayBeEdited: true, Album: "" });
        Assert.True(photos[2] is { IsVideo: true, IsLive: false, Name: "IMG_0008.MOV" });
    }

    [Fact]
    public void An_unknown_database_is_refused_with_a_clear_reason()
    {
        string path = Database(35, 3, "ALTER TABLE ZASSET RENAME TO ZSOMETHING;");
        Assert.Equal(PhoneProblem.UnknownPhotoLibrary, Assert.Throws<PhoneException>(() => PhotoLibrary.Parse(path)).Problem);
    }
}
