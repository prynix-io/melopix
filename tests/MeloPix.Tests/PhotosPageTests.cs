using MeloPix.Services;

namespace MeloPix.Tests;

public sealed class PhotosPageTests
{
    private sealed class FakePhotoClient : IPhotoClient
    {
        public List<PhonePhoto> Photos { get; } = [];
        public Exception? Problem { get; set; }
        public int Reads { get; private set; }
        public List<(string[] Ids, string Folder, bool Originals)> Copies { get; } = [];
        public Func<CancellationToken, CopyOutcome>? OnCopy { get; set; }

        public IReadOnlyList<PhonePhoto> ReadPhotos(Action<double> progress, CancellationToken stop)
        {
            Reads++;
            progress(0.5);
            return Problem is null ? Photos.ToList() : throw Problem;
        }

        public void ReadThumbnails(IReadOnlyList<PhonePhoto> photos, Action<PhonePhoto, byte[]?> got)
        {
            foreach (PhonePhoto photo in photos) got(photo, photo.Id == "b" ? [1, 2, 3] : null);
        }

        public IReadOnlyList<byte[]?> HashPhotos(IReadOnlyList<PhonePhoto> photos, CancellationToken stop) => photos.Select(_ => (byte[]?)null).ToList();

        public CopyOutcome CopyPhotos(IReadOnlyList<PhonePhoto> photos, string folder, bool keepOriginals, Action<int, long> progress, CancellationToken stop)
        {
            Copies.Add((photos.Select(p => p.Id).ToArray(), folder, keepOriginals));
            progress(photos.Count - 1, 1);
            return OnCopy?.Invoke(stop) ?? new CopyOutcome(photos.Count, 0, [], null);
        }
    }

    private readonly FakePhone _phone = new();
    private readonly FakePhotoClient _client = new();
    private readonly MainViewModel _model;
    private PhotosViewModel Page => _model.Photos;

    public PhotosPageTests()
    {
        PhonePhoto New(string id, int month, string album = "") =>
            new(id, id + ".JPG", $"/DCIM/{id}.JPG", new DateTimeOffset(2026, month, 5, 12, 0, 0, TimeSpan.Zero), 2_000_000) { IsSynced = album != "", Album = album };
        _client.Photos.AddRange([New("a", 11), New("b", 12), New("c", 12), New("d", 1, "201808__")]);
        _model = new MainViewModel(_phone, photos: _client);
        Page.ChooseFolder = () => @"C:\somewhere";
    }

    private static async Task Until(Func<bool> done)
    {
        for (int i = 0; i < 300 && !done(); i++) await Task.Delay(10);
        Assert.True(done());
    }

    private async Task Open()
    {
        await _model.RefreshPhoneAsync();
        _model.IsPhotosPage = true;
        await Until(() => Page.HasPhotos && !Page.IsWorking);
    }

    [Fact]
    public async Task The_list_is_read_only_when_the_page_is_opened_and_only_once()
    {
        await _model.RefreshPhoneAsync();
        Assert.Equal(0, _client.Reads);
        await Open();
        Assert.True(_model is { IsAddPage: false, IsPhonePage: false, IsPhotosPage: true });
        Assert.Equal([("202612__", false, 2), ("202611__", false, 1), ("201808__", true, 1)], Page.Groups.Select(g => (g.Name, g.IsSynced, g.Photos.Count)));
        Assert.Equal("4 items on the iPhone", Page.Summary);
        Assert.False(Page.CanCopy);
        _model.IsAddPage = true;
        _model.IsPhotosPage = true;
        Assert.Equal(1, _client.Reads);
    }

    [Fact]
    public async Task Ticks_of_groups_and_photos_agree_and_only_ticked_photos_are_copied()
    {
        await Open();
        PhotoGroup december = Page.Groups[0];
        december.ToggleCommand.Execute(null);
        Assert.True(december.IsTicked);
        december.Photos[0].IsTicked = false;
        Assert.Null(december.IsTicked);
        Page.Groups[2].ToggleCommand.Execute(null);
        Assert.Equal("Copy 2 items to PC", Page.CopyText);
        Page.KeepOriginals = true;
        await Page.CopyAsync();
        var copy = Assert.Single(_client.Copies);
        Assert.Equal([december.Photos[1].Photo.Id, "d"], copy.Ids);
        Assert.Equal((@"C:\somewhere", true), (copy.Folder, copy.Originals));
        Assert.Equal((NoticeKind.Success, "Copied 2 items"), (Page.NoticeKind, Page.Notice));
        Assert.True(Page.HasCopied);
    }

    [Fact]
    public async Task Nothing_is_copied_without_a_folder()
    {
        await Open();
        Page.Groups[0].ToggleCommand.Execute(null);
        Page.ChooseFolder = () => null;
        await Page.CopyAsync();
        Assert.Empty(_client.Copies);
    }

    [Fact]
    public async Task Songs_wait_while_photos_are_copied_and_stopping_says_what_is_left()
    {
        await Open();
        Page.Groups[0].ToggleCommand.Execute(null);
        _client.OnCopy = stop => { stop.WaitHandle.WaitOne(5000); return new CopyOutcome(1, 0, [], null); };
        Task copy = Page.CopyAsync();
        Assert.True(Page.IsCopying && _model.IsBusy && _model.PhoneSongs.IsBusyElsewhere);
        Page.Stop();
        await copy;
        Assert.False(_model.IsBusy || _model.PhoneSongs.IsBusyElsewhere);
        Assert.Equal("Stopped. Copied 1 item, 1 left. Copy to the same folder again to continue", Page.Notice);
    }

    [Fact]
    public async Task A_folder_that_cannot_be_written_is_not_called_an_unreadable_file()
    {
        await Open();
        Page.Groups[1].ToggleCommand.Execute(null);
        _client.OnCopy = _ => new CopyOutcome(0, 0, [], new IOException("x"));
        await Page.CopyAsync();
        Assert.Equal((NoticeKind.Error, "Copied 0 items, 1 left. Couldn't write to that folder. Check the drive, or choose another folder"), (Page.NoticeKind, Page.Notice));
    }

    [Fact]
    public async Task Unplugging_empties_the_page_and_plugging_in_reads_again()
    {
        await Open();
        _phone.Problem = new PhoneException(PhoneProblem.NoPhone, "x");
        await _model.RefreshPhoneAsync();
        Assert.False(Page.HasPhotos || Page.CanRefresh);
        _phone.Problem = null;
        await _model.RefreshPhoneAsync();
        await Until(() => Page.HasPhotos && !Page.IsWorking);
        Assert.Equal(2, _client.Reads);
    }

    [Fact]
    public async Task A_phone_that_is_not_ready_for_songs_still_shows_its_photos()
    {
        _phone.ReadProblem = new PhoneException(PhoneProblem.NeverSynced, "x");
        await Open();
        Assert.Equal(PhoneState.Problem, _model.PhoneState);
        Assert.Equal(3, Page.Groups.Count);
    }

    [Fact]
    public async Task A_failed_read_says_why_and_refresh_tries_again()
    {
        _client.Problem = new PhoneException(PhoneProblem.UnknownPhotoLibrary, "x");
        await _model.RefreshPhoneAsync();
        _model.IsPhotosPage = true;
        await Until(() => Page.NoticeKind == NoticeKind.Error && !Page.IsWorking);
        Assert.StartsWith("This iOS version stores photos", Page.EmptyText);
        _client.Problem = null;
        await Page.LoadAsync(again: true);
        Assert.True(Page.HasPhotos);
    }

    [Fact]
    public async Task Missing_and_damaged_pictures_leave_an_empty_tile()
    {
        await Open();
        foreach (PhotoItem photo in Page.Groups[0].Photos) Assert.Null(photo.Picture);
        await Task.Delay(100);
        Assert.All(Page.Groups[0].Photos, p => Assert.Null(p.Picture));
        Page.Columns = 1;
        Assert.Equal(3, Page.Rows.Count);
    }

    [Fact]
    public async Task The_photos_of_all_ticked_groups_are_shown_and_a_wrong_click_can_be_taken_back()
    {
        await Open();
        string[] Shown() => Page.Rows.OfType<PhotoGroup>().Select(g => g.Name).ToArray();
        int Photos() => Page.Rows.OfType<PhotoRow>().Sum(r => r.Photos.Count);
        Assert.Equal(["202612__"], Shown());
        // The group shown at the start isn't ticked, so it makes room for the ones that are.
        Page.Groups[2].ToggleCommand.Execute(null);
        Page.Groups[1].ToggleCommand.Execute(null);
        Assert.Equal(["202611__", "201808__"], Shown());
        Assert.Equal((2, "Copy 2 items to PC", "1 · all selected"), (Photos(), Page.CopyText, Page.Groups[1].Ticked));

        // Looking into another group adds it for as long as it is the one clicked.
        Page.Selected = Page.Groups[0];
        Assert.Equal(["202612__", "202611__", "201808__"], Shown());
        Page.Selected = Page.Groups[1];
        Assert.Equal(["202611__", "201808__"], Shown());

        PhotoItem photo = Page.Groups[2].Photos[0];
        photo.IsTicked = false;
        Assert.Equal(["202611__", "201808__"], Shown());
        photo.IsTicked = true;
        Page.Groups[2].ToggleCommand.Execute(null);
        Assert.Equal(["202611__"], Shown());

        Page.TickAllCommand.Execute(null);
        Assert.Equal((4, "Copy 4 items to PC"), (Photos(), Page.CopyText));
        Page.ClearCommand.Execute(null);
        Assert.Equal(["202611__"], Shown());
    }
}
