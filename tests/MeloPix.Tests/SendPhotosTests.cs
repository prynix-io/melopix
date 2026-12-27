using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MeloPix.Services;

namespace MeloPix.Tests;

public sealed class SendPhotosTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("MeloPixTests").FullName;
    private static readonly DateTimeOffset Noon = new(2024, 3, 5, 12, 30, 15, TimeSpan.FromHours(7));

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Write(string name, byte[] bytes, DateTimeOffset? taken = null)
    {
        string path = Path.Combine(_folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        File.SetLastWriteTimeUtc(path, (taken ?? Noon).UtcDateTime);
        return path;
    }

    private static byte[] Picture(BitmapEncoder encoder, byte shade = 90, BitmapMetadata? about = null)
    {
        byte[] pixels = Enumerable.Repeat(shade, 8 * 8 * 3).ToArray();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(8, 8, 96, 96, PixelFormats.Rgb24, null, pixels, 24), null, about, null));
        using var file = new MemoryStream();
        encoder.Save(file);
        return file.ToArray();
    }

    private static async Task<byte[]> Bytes(PhotoContent content)
    {
        using var all = new MemoryStream();
        await using FileStream file = content.Open();
        await content.WriteAsync(file, all, default);
        Assert.Equal(content.Length, all.Length);
        return all.ToArray();
    }

    // ---- Dates ----

    [Fact]
    public async Task A_jpeg_without_a_date_gets_the_date_of_the_file_and_the_file_stays_as_it_is()
    {
        byte[] before = Picture(new JpegBitmapEncoder());
        string path = Write("a.jpg", before);
        PhotoContent content = PhotoDate.Prepare(path, Noon);
        Assert.True(content.IsChanged);
        BitmapFrame frame = BitmapDecoder.Create(new MemoryStream(await Bytes(content)), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        Assert.Equal(new DateTime(2024, 3, 5, 12, 30, 15), DateTime.Parse(((BitmapMetadata)frame.Metadata).DateTaken));
        Assert.Equal(8, frame.PixelWidth);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task Other_details_in_a_jpeg_survive_and_a_date_inside_wins()
    {
        var about = new BitmapMetadata("jpg") { CameraModel = "Old camera", Title = "Sea" };
        PhotoContent added = PhotoDate.Prepare(Write("a.jpg", Picture(new JpegBitmapEncoder(), about: about)), Noon);
        var after = (BitmapMetadata)BitmapDecoder.Create(new MemoryStream(await Bytes(added)), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0].Metadata;
        Assert.Equal("Old camera", after.CameraModel);
        Assert.Equal(new DateTime(2024, 3, 5, 12, 30, 15), DateTime.Parse(after.DateTaken));

        // What was dated once has a date, so it is left alone.
        string dated = Write("b.jpg", await Bytes(added));
        Assert.False(PhotoDate.Prepare(dated, Noon.AddYears(1)).IsChanged);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_date_is_added_to_a_block_of_either_byte_order(bool little)
    {
        byte[] empty = little ? [0x49, 0x49, 0x2A, 0, 8, 0, 0, 0, 0, 0, 0, 0, 0, 0] : [0x4D, 0x4D, 0, 0x2A, 0, 0, 0, 8, 0, 0, 0, 0, 0, 0];
        byte[] dated = PhotoDate.WithDate(empty, Noon)!;
        Assert.Contains("2024:03:05 12:30:15\0", Encoding.ASCII.GetString(dated));
        Assert.Contains("+07:00\0", Encoding.ASCII.GetString(dated));
        Assert.Null(PhotoDate.WithDate(dated, Noon));
    }

    [Fact]
    public async Task A_png_gets_a_date_once()
    {
        PhotoContent content = PhotoDate.Prepare(Write("a.png", Picture(new PngBitmapEncoder())), Noon);
        Assert.True(content.IsChanged);
        byte[] dated = await Bytes(content);
        Assert.Equal(8, BitmapDecoder.Create(new MemoryStream(dated), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0].PixelWidth);
        Assert.Contains("eXIf", Encoding.ASCII.GetString(dated));
        Assert.False(PhotoDate.Prepare(Write("b.png", dated), Noon).IsChanged);
    }

    [Fact]
    public async Task A_video_gets_a_date_only_where_it_has_none()
    {
        static byte[] Atom(string kind, byte[] body) => [0, 0, 0, (byte)(body.Length + 8), .. Encoding.ASCII.GetBytes(kind), .. body];
        byte[] Video(byte date) => [.. Atom("ftyp", new byte[8]), .. Atom("mdat", new byte[20]), .. Atom("moov", Atom("mvhd", [0, 0, 0, 0, 0, 0, 0, date, .. new byte[12]]))];
        string path = Write("a.mov", Video(0));
        PhotoContent content = PhotoDate.Prepare(path, Noon);
        byte[] dated = await Bytes(content);
        Assert.Equal(new FileInfo(path).Length, dated.Length);
        uint seconds = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(dated.AsSpan(16 + 28 + 8 + 8 + 4));
        Assert.Equal(Noon.ToUniversalTime(), new DateTimeOffset(1904, 1, 1, 0, 0, 0, TimeSpan.Zero).AddSeconds(seconds));
        Assert.False(PhotoDate.Prepare(Write("b.mov", Video(9)), Noon).IsChanged);
    }

    [Fact]
    public async Task A_damaged_file_is_sent_as_it_is()
    {
        foreach (string name in new[] { "a.jpg", "a.png", "a.mov", "a.heic" })
        {
            byte[] bytes = [0xFF, 0xD8, 0xFF, 0xE1, 0, 40, 1, 2, 3];
            Assert.Equal(bytes, await Bytes(PhotoDate.Prepare(Write(name, bytes), Noon)));
        }
    }

    // ---- Names ----

    private static PhonePhoto OnPhone(string id, string name, long size, DateTimeOffset? taken = null, DateTimeOffset? added = null) =>
        new(id, name, "/DCIM/111APPLE/" + name, taken ?? Noon, size) { Added = added ?? DateTimeOffset.Now };

    [Fact]
    public void A_photo_gets_its_old_name_back_also_after_a_restart()
    {
        string path = Path.Combine(_folder, "names.json");
        var memory = new PhotoMemory(path);
        DateTimeOffset start = DateTimeOffset.Now;
        memory.Add([new("DSC_1.JPG", 100, Noon, start, 90), new("Sea.HEIC", 200, Noon, start, 200), new("Lost.PNG", 300, Noon, start, 300)]);
        PhonePhoto[] phone =
        [
            OnPhone("old", "IMG_1.JPG", 100, added: start.AddDays(-9)), OnPhone("1", "IMG_1148.JPG", 100, Noon.AddDays(1)),
            // Rewritten by the phone, so only date and kind are left.
            OnPhone("2", "IMG_1149.HEIC", 201), OnPhone("3", "IMG_1150.JPG", 300),
        ];
        Assert.Equal(["IMG_1.JPG", "DSC_1.JPG", "Sea.HEIC", "IMG_1150.JPG"], memory.Apply(phone).Select(p => p.Name));
        Assert.Equal(1, memory.Unseen(start));
        Assert.Equal(new PcFile(90, Noon), new PhotoMemory(path).Apply(phone)[1].SentFrom);
        memory.Folder = "F:\\photos";
        Assert.Equal("F:\\photos", new PhotoMemory(path).Folder);
        Assert.Equal(["IMG_1.JPG", "DSC_1.JPG", "Sea.HEIC", "IMG_1150.JPG"], new PhotoMemory(path).Apply(phone).Select(p => p.Name));
    }

    [Fact]
    public void A_broken_memory_file_does_not_stop_the_program()
    {
        string path = Path.Combine(_folder, "names.json");
        File.WriteAllText(path, "{ nonsense");
        Assert.Equal(0, new PhotoMemory(path).Unseen(default));
    }

    // ---- The page for the phone ----

    private static HttpClient Phone() => new(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true });

    [Fact]
    public async Task The_phone_gets_the_page_the_list_and_the_files_and_a_stranger_gets_nothing()
    {
        byte[] picture = Picture(new JpegBitmapEncoder());
        var photo = new OutgoingPhoto("ทะเล 1.jpg", PhotoDate.Prepare(Write("a.jpg", picture), Noon), Noon);
        string gone = Write("b.jpg", picture);
        var second = new OutgoingPhoto("b.jpg", PhotoDate.Prepare(gone, Noon), Noon);
        File.Delete(gone);
        string kept = Path.Combine(_folder, "page.pfx");
        using var certificate = PhotoCertificate.Get(kept, _ => { });
        using var sender = new PhotoSender([photo, second], certificate, _ => { }, IPAddress.Loopback, 0);
        var saved = new List<int>();
        sender.Saved += saved.AddRange;
        string page = sender.Address(IPAddress.Loopback);
        using HttpClient phone = Phone();

        Assert.Contains("navigator.share", await phone.GetStringAsync(page));
        JsonElement list = JsonDocument.Parse(await phone.GetStringAsync(page + "list")).RootElement;
        Assert.Equal(["ทะเล 1.jpg", "b.jpg"], list.GetProperty("left").EnumerateArray().Select(p => p.GetProperty("name").GetString()));
        Assert.Equal(await Bytes(photo.Content), await phone.GetByteArrayAsync(page + "file/0"));
        Assert.Equal(HttpStatusCode.NotFound, (await phone.GetAsync(page + "file/1")).StatusCode);

        // Asked twice, counted once.
        await phone.GetAsync(page + "saved?0");
        await phone.GetAsync(page + "saved?0,7,-1,x");
        Assert.Equal([0], saved);
        Assert.Equal(1, JsonDocument.Parse(await phone.GetStringAsync(page + "list")).RootElement.GetProperty("left").GetArrayLength());

        string root = new Uri(page).GetLeftPart(UriPartial.Authority);
        foreach (string path in new[] { "/", "/list", "/0000/file/0", new Uri(page).AbsolutePath + "file/9", new Uri(page).AbsolutePath + "../a.jpg" })
            Assert.Equal(HttpStatusCode.NotFound, (await phone.GetAsync(root + path)).StatusCode);

        using var again = PhotoCertificate.Get(kept, _ => { });
        Assert.Equal(certificate.Thumbprint, again.Thumbprint);
    }

    // ---- The page in the window ----

    private sealed class Library : IPhotoClient
    {
        public List<PhonePhoto> Photos { get; } = [];
        public Dictionary<string, byte[]> Files { get; } = [];
        public Exception? Problem { get; set; }
        public ManualResetEventSlim Ready { get; } = new(true);
        public IReadOnlyList<PhonePhoto> ReadPhotos(Action<double> progress, CancellationToken stop)
        {
            Ready.Wait(TimeSpan.FromSeconds(10), stop);
            return Problem is null ? Photos.ToList() : throw Problem;
        }
        public void ReadThumbnails(IReadOnlyList<PhonePhoto> photos, Action<PhonePhoto, byte[]?> got) { }
        public CopyOutcome CopyPhotos(IReadOnlyList<PhonePhoto> photos, string folder, bool keepOriginals, Action<int, long> progress, CancellationToken stop) => throw new NotSupportedException();
        public IReadOnlyList<byte[]?> HashPhotos(IReadOnlyList<PhonePhoto> photos, CancellationToken stop) =>
            photos.Select(p => Files.TryGetValue(p.Id, out byte[]? file) ? System.Security.Cryptography.SHA256.HashData(file) : null).ToList();
    }

    private readonly Library _library = new();

    private async Task<MainViewModel> Window(bool connected = true)
    {
        var model = new MainViewModel(new FakePhone { Problem = connected ? null : new PhoneException(PhoneProblem.NoPhone, "x") }, photos: _library);
        model.SendPhotos.Settle = TimeSpan.Zero;
        model.SendPhotos.Listen = IPAddress.Loopback;
        model.SendPhotos.FindNetworks = () => [new PhoneNetwork("Test", IPAddress.Loopback)];
        await model.RefreshPhoneAsync();
        model.IsAddPhotosPage = true;
        if (connected && _library.Photos.Count > 0) await Until(() => model.Photos.All.Count > 0);
        return model;
    }

    private static async Task Until(Func<bool> done)
    {
        for (int i = 0; i < 500 && !done(); i++) await Task.Delay(10);
        Assert.True(done());
    }

    [Fact]
    public async Task Photos_on_the_phone_are_left_out_under_any_name_but_not_the_synced_ones()
    {
        byte[] renamed = [1, 1, 1, 1], chance = [2, 2, 2, 2, 2], synced = [3, 3, 3, 3, 3, 3], fresh = [4];
        _library.Photos.AddRange([OnPhone("r", "IMG_1148.HEIC", 4, Noon.AddDays(3)), OnPhone("c", "IMG_1149.HEIC", 5, Noon.AddDays(3)),
            OnPhone("n", "SAME.HEIC", 99), OnPhone("s", "S.HEIC", 6) with { IsSynced = true }]);
        _library.Files["r"] = renamed;
        _library.Files["c"] = [9, 9, 9, 9, 9];
        SendPhotosViewModel page = (await Window()).SendPhotos;
        Write("in/renamed.heic", renamed);
        Write("in/chance.heic", chance);
        Write("in/deeper/same.heic", [5, 5]);
        Write("in/s.heic", synced);
        Write("in/fresh.heic", fresh);
        Write("in/fresh copy.heic", fresh);
        Write("in/notes.txt", [1]);
        await page.AddAsync([Path.Combine(_folder, "in")]);
        Assert.Contains("1 item left out, the same as others in the list", page.Notice);
        Assert.Equal(["renamed.heic", "same.heic"], page.Items.Where(i => i.State == SendState.OnPhone).Select(i => i.Name).Order());
        Assert.Equal(5, page.Items.Count);
        Assert.Equal("Send 3 items to iPhone", page.SendText);
        page.SkipKnown = false;
        Assert.Equal("Send 5 items to iPhone", page.SendText);
    }

    [Fact]
    public async Task What_the_phone_saved_is_checked_and_keeps_its_name()
    {
        _library.Photos.Add(OnPhone("x", "IMG_1.HEIC", 77, added: Noon));
        MainViewModel model = await Window();
        SendPhotosViewModel page = model.SendPhotos;
        await page.AddAsync([Write("Sea.heic", [1, 2, 3]), Write("Hill.heic", [1, 2]), Write("Bad.heic", [1])]);
        await page.StartAsync();
        Assert.True(page.IsSending && page.Code is not null);
        string address = page.Address!;
        using HttpClient phone = Phone();
        await phone.GetAsync(address);
        await Until(() => page.IsOpened);
        await phone.GetAsync(address + "skipped?2");
        _library.Photos.Add(OnPhone("new", "IMG_1200.HEIC", 3));
        await phone.GetAsync(address + "saved?0,1");
        await Until(() => page.NoticeKind == NoticeKind.Error && !page.IsSending);
        Assert.StartsWith("1 item of 2 not found in the Library of the connected iPhone · 1 item could not be saved", page.Notice);
        Assert.Equal("Sea.heic", model.Photos.All.Single(p => p.Id == "new").Name);
        Assert.Equal([SendState.Sent, SendState.Sent, SendState.Refused], page.Items.Select(i => i.State));
        // Only the one that failed is left to send.
        Assert.Equal("Send 1 item to iPhone", page.SendText);
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => phone.GetAsync(address));
    }

    [Fact]
    public async Task Stopping_closes_the_page_and_works_without_a_cable()
    {
        SendPhotosViewModel page = (await Window(connected: false)).SendPhotos;
        await page.AddAsync([Write("a.heic", [1, 2, 3]), Write("b.heic", [1, 2])]);
        await page.StartAsync();
        string address = page.Address!;
        using HttpClient phone = Phone();
        await phone.GetAsync(address + "saved?1");
        await Until(() => page.Progress > 0);
        page.Stop();
        Assert.Equal("Stopped. 1 of 2 items saved. Send again for the rest", page.Notice);
        Assert.Null(page.Code);
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => phone.GetAsync(address));
        Assert.Equal("Send 1 item to iPhone", page.SendText);
    }

    [Fact]
    public async Task Nothing_is_sent_before_the_list_of_the_phone_is_known()
    {
        _library.Ready.Reset();
        SendPhotosViewModel page = (await Window()).SendPhotos;
        await page.AddAsync([Write("a.heic", [1])]);
        // The button works while the list is read, and the sending waits for it.
        Assert.Equal((true, "Reading what is on the iPhone"), (page.CanSend, page.CheckText));
        Task start = page.StartAsync();
        Assert.Equal((true, false, false, "Getting ready"), (page.IsWaiting, page.IsSending, page.CanChange, page.SendText));
        _library.Photos.Add(OnPhone("a", "IMG_7.HEIC", 1, Noon.AddDays(1)));
        _library.Files["a"] = [1];
        _library.Ready.Set();
        await start;
        Assert.Equal((false, false, "", "All of these are on the iPhone already"), (page.CanSend, page.IsWorking, page.CheckText, page.Notice));
    }

    [Fact]
    public async Task Waiting_for_the_list_ends_in_the_code_or_can_be_stopped()
    {
        _library.Ready.Reset();
        SendPhotosViewModel page = (await Window()).SendPhotos;
        await page.AddAsync([Write("a.heic", [1])]);
        Task start = page.StartAsync();
        page.Stop();
        await start;
        Assert.Equal((false, true, "Stopped. Nothing was sent"), (page.IsWorking, page.CanSend, page.Notice));
        start = page.StartAsync();
        _library.Ready.Set();
        await start;
        Assert.True(page.IsSending && page.Code is not null);
        page.Stop();
    }

    [Fact]
    public async Task When_the_list_cannot_be_read_nothing_is_sent_unless_the_user_says_so()
    {
        _library.Problem = new PhoneException("x");
        SendPhotosViewModel page = (await Window()).SendPhotos;
        await page.AddAsync([Write("a.heic", [1])]);
        await Until(() => page.CanSend);
        await page.StartAsync();
        Assert.Equal((false, NoticeKind.Error), (page.IsSending, page.NoticeKind));
        page.SkipKnown = false;
        await page.StartAsync();
        Assert.True(page.IsSending);
        page.Stop();
    }

    [Fact]
    public async Task Without_a_network_it_says_so()
    {
        SendPhotosViewModel page = (await Window()).SendPhotos;
        page.FindNetworks = () => [];
        await page.AddAsync([Write("a.heic", [1])]);
        await page.StartAsync();
        Assert.Equal((false, NoticeKind.Error), (page.IsSending, page.NoticeKind));
    }
}

public sealed class GuideTests
{
    [Fact]
    public void The_guide_goes_step_by_step_and_every_picture_is_in_the_program()
    {
        var guide = new GuideViewModel();
        Assert.Equal((false, true, "Step 1 of 4"), (guide.BackCommand.CanExecute(null), guide.NextCommand.CanExecute(null), guide.Current.Label));
        for (int i = 0; i < 9; i++) guide.NextCommand.Execute(null);
        Assert.Equal((true, false, "Wait for Finished"), (guide.IsLast, guide.NextCommand.CanExecute(null), guide.Current.Heading));
        guide.BackCommand.Execute(null);
        Assert.Equal("Step 3 of 4", guide.Current.Label);

        using Stream resources = typeof(GuideViewModel).Assembly.GetManifestResourceStream("MeloPix.g.resources")!;
        using var reader = new System.Resources.ResourceReader(resources);
        HashSet<string> names = reader.Cast<System.Collections.DictionaryEntry>().Select(e => (string)e.Key).ToHashSet();
        Assert.All(guide.Steps, s => Assert.Contains(s.Picture.Split("component/")[1].ToLowerInvariant(), names));
    }
}
