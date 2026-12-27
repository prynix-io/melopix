using MeloPix.Services;

namespace MeloPix.Tests;

public class PhoneSongsTests
{
    private readonly FakePhone _phone = new();
    private readonly MainViewModel _model;
    private PhoneSongsViewModel Page => _model.PhoneSongs;

    public PhoneSongsTests()
    {
        _model = new MainViewModel(_phone);
        Page.Confirm = _ => true;
    }

    private void OnPhone(string title, string artist = "", string album = "", bool canChange = true) =>
        _phone.Songs.Add(new PhoneSong(_phone.Songs.Count + 1, title, artist, album, 1000, "x") { AlbumArtist = artist, CanChangeGroup = canChange });

    /// <summary>Connects and takes every artist from the titles, as the button does.</summary>
    private async Task ConnectAndFillAsync()
    {
        await _model.RefreshPhoneAsync();
        Page.FillCommand.Execute(null);
    }

    private PhoneSongItem Song(string title) => Page.Songs.Single(s => s.Title == title);

    // The titles are the ones on the user's phone.
    [Theory]
    [InlineData("BLACKPINK - Shut Down MV", "BLACKPINK", true)]
    [InlineData("Bell Warisara- เอาปากกามาวง", "Bell Warisara", true)]
    [InlineData("PARIS, PEARWAH - รักติดไซเรน", "PARIS, PEARWAH", true)]
    [InlineData("HANNI (NewJeans) - Lucky", "HANNI (NewJeans)", true)]
    [InlineData("03. T-Pop Star - เพลง - สด", "T-Pop Star", true)]
    [InlineData("Backstreet Boys  Shape - Of My Heart", "Backstreet Boys Shape", false)]
    [InlineData("Loco  Punch - Say Yes", "Loco Punch", false)]
    [InlineData("City Hunter OST - Girl's Day", "City Hunter OST", false)]
    [InlineData("NewJeans Attention", "NewJeans", false)]
    [InlineData("pixxie - เกินต้าน", "PiXXiE", true)]
    public void Artist_is_read_from_the_title(string title, string artist, bool sure)
    {
        PhoneSong[] songs = [new(1, "NewJeans - Ditto", "", "", 1, "x"), new(2, "อื่น", "PiXXiE", "", 1, "x"), new(3, title, "", "", 1, "x")];
        Assert.Equal(new ArtistGuess(artist, sure), new ArtistGuesser(songs).Guess(title));
    }

    [Theory]
    [InlineData("เพลงไม่มีขีด")]
    [InlineData("Jay-Z")]
    [InlineData(" - ชื่อ")]
    public void No_artist_is_made_up(string title) => Assert.Null(new ArtistGuesser([new(1, title, "", "", 1, "x")]).Guess(title));

    [Theory]
    [InlineData("BLACKPINK", "Blackpink", true)]
    [InlineData("ก้อง", "ก่อง", true)]
    [InlineData("Beyonce", "Beyoncé", true)]
    [InlineData("นา", "นี", false)]
    [InlineData("4EVE", "4EVER", false)]
    public void Names_the_phone_would_merge_are_recognised(string a, string b, bool same) => Assert.Equal(same, PhoneNames.SameGroup.Equals(a, b));

    [Fact]
    public async Task The_table_shows_what_is_on_the_phone_until_something_is_changed()
    {
        OnPhone("A - หนึ่ง"); OnPhone("B OST - สอง"); OnPhone("สาม", "C", "D"); OnPhone("สี่");
        await _model.RefreshPhoneAsync();
        Assert.All(Page.Songs, s => Assert.Equal((s.Stored.Artist, s.Stored.Album, false), (s.Artist, s.Album, s.HasChanges)));
        Assert.Equal(3, Page.Songs.Count(s => s.State == EditState.NoArtist));
        Assert.Equal("3 songs without an artist on the iPhone", Page.Summary);
        Assert.False(Page.CanSave);

        Assert.Equal("Fill in artist for 2 songs", Page.FillText);
        Page.FillCommand.Execute(null);
        Assert.Equal((EditState.Check, EditState.Edited, EditState.NoArtist), (Song("B OST - สอง").State, Song("A - หนึ่ง").State, Song("สี่").State));
        Assert.Equal(("A", "A", "A"), (Song("A - หนึ่ง").Artist, Song("A - หนึ่ง").Album, Song("A - หนึ่ง").AlbumArtist));
        Assert.True(Song("A - หนึ่ง").IsArtistChanged && !Song("สาม").IsArtistChanged);
        Assert.Equal("Not saved yet. On the iPhone: (blank)", Song("A - หนึ่ง").StoredArtist);
        Assert.Equal("Save 2 songs to iPhone", Page.SaveText);
        Assert.False(Page.CanFill);

        string text = "";
        Page.Confirm = t => { text = t; return false; };
        await Page.SaveAsync();
        Assert.Contains("1 is still marked \"Check artist\"", text);
        Assert.Empty(_phone.Edits);
    }

    [Fact]
    public async Task Only_ticked_songs_are_filled_in_and_every_change_is_saved()
    {
        OnPhone("A - หนึ่ง"); OnPhone("A - สอง"); OnPhone("B OST - สาม");
        await _model.RefreshPhoneAsync();
        Page.SetSelection([Song("A - หนึ่ง"), Song("B OST - สาม")]);
        Assert.Equal("Fill in artist for 2 selected", Page.FillText);
        Page.FillCommand.Execute(null);
        Page.SetSelection([Song("A - สอง")]);
        await Page.SaveAsync();
        Assert.Equal([3L, 1L], _phone.Edits.Select(e => e.Song.Id).OrderDescending());
        Assert.All(_phone.Edits, e => Assert.Null(e.Change.Title));
        Assert.Equal(NoticeKind.Success, Page.NoticeKind);
        Assert.Equal((EditState.Unchanged, "A"), (Song("A - หนึ่ง").State, Song("A - หนึ่ง").Artist));
        Assert.Equal((EditState.NoArtist, ""), (Song("A - สอง").State, Song("A - สอง").Artist));
        Assert.False(Page.CanSave);
    }

    [Fact]
    public async Task Correcting_the_artist_carries_the_album_along()
    {
        OnPhone("Backstreet Boys  Shape - Of My Heart");
        await ConnectAndFillAsync();
        PhoneSongItem song = Page.Songs[0];
        Page.SetSelection([song]);
        Page.Editor.Artist = "Backstreet Boys";
        Assert.Equal(("Backstreet Boys", "Backstreet Boys"), (song.Album, song.AlbumArtist));
        Assert.True(song.WillSave);
        Page.Editor.Album = "Hits";
        Page.Editor.Artist = "BSB";
        Assert.Equal(("Hits", "BSB"), (song.Album, song.AlbumArtist));
        Page.RestoreCommand.Execute(null);
        Assert.Equal(("", EditState.NoArtist, false), (song.Artist, song.State, song.WillSave));
    }

    [Fact]
    public async Task Shared_artist_is_locked_but_title_and_album_are_not()
    {
        OnPhone("a", "X", " ", canChange: false);
        await _model.RefreshPhoneAsync();
        PhoneSongItem song = Page.Songs[0];
        song.Artist = song.AlbumArtist = "Y";
        Assert.False(song.HasChanges);
        song.Title = "b";
        Assert.Null(song.Change.Group);
        song.Album = "ใหม่";
        Assert.Equal(new SongGroup("X", "ใหม่", "X"), song.Change.Group);
    }

    [Fact]
    public async Task Other_spelling_of_an_artist_is_not_saved()
    {
        OnPhone("a", "PiXXiE", "x", canChange: false); OnPhone("Q - b"); OnPhone("R - c");
        await ConnectAndFillAsync();
        Song("Q - b").Artist = "PIXXIE";
        Assert.Equal((EditState.Invalid, "Spell as PiXXiE"), (Song("Q - b").State, Song("Q - b").StateText));
        Song("Q - b").Artist = "r";
        Assert.Contains(Page.Songs, s => s.State == EditState.Invalid);
        Song("Q - b").Artist = "";
        Assert.Equal(EditState.NoArtist, Song("Q - b").State);
        Song("Q - b").Artist = "Q";
        Song("Q - b").Album = " ";
        Assert.Equal("Enter an album", Song("Q - b").StateText);
        Assert.Equal("Save 1 song to iPhone", Page.SaveText);
    }

    [Fact]
    public async Task Failure_stops_there_and_keeps_the_rest_for_another_try()
    {
        OnPhone("A - 1"); OnPhone("B - 2"); OnPhone("C - 3");
        await ConnectAndFillAsync();
        _phone.OnEdit = at => { if (at == 1) throw new PhoneException(PhoneProblem.Disconnected, "x"); };
        await Page.SaveAsync();
        Assert.Contains("Saved 1 of 3 songs, stopped at \"B - 2\"", Page.Notice);
        Assert.Equal((EditState.Unchanged, EditState.Failed, EditState.Edited), (Song("A - 1").State, Song("B - 2").State, Song("C - 3").State));
        _phone.OnEdit = null;
        await Page.SaveAsync();
        Assert.Equal(3, _phone.Edits.Count);
        Assert.All(_phone.Songs, s => Assert.NotEqual("", s.Artist));
    }

    [Fact]
    public async Task Stopping_finishes_the_current_song_only()
    {
        OnPhone("A - 1"); OnPhone("B - 2");
        await ConnectAndFillAsync();
        _phone.OnEdit = _ => Page.StopCommand.Execute(null);
        await Page.SaveAsync();
        Assert.Single(_phone.Edits);
        Assert.Contains("Saved 1 song, 1 not changed yet", Page.Notice);
        Assert.True(Page.CanSave);
    }

    [Fact]
    public async Task Unsaved_edits_survive_unplugging()
    {
        OnPhone("A - 1");
        await _model.RefreshPhoneAsync();
        Page.Songs[0].Title = "ใหม่";
        _phone.Problem = new PhoneException(PhoneProblem.NoPhone, "x");
        await _model.RefreshPhoneAsync();
        Assert.False(Page.CanSave);
        _phone.Problem = null;
        await _model.RefreshPhoneAsync();
        Assert.Equal("ใหม่", Page.Songs[0].Title);
        Assert.True(Page.CanSave);
    }

    [Fact]
    public async Task The_table_is_empty_without_a_phone_and_changes_wait_for_their_own_phone()
    {
        OnPhone("a", "X", "One"); OnPhone("b", "Y", "Two");
        await _model.RefreshPhoneAsync();
        Page.SetSelection([Song("a")]);
        Page.Editor.Genre = "Pop";
        _phone.Problem = new PhoneException(PhoneProblem.NoPhone, "x");
        await _model.RefreshPhoneAsync();
        Assert.Equal((false, false, false, 1), (Page.HasSongs, Page.Editor.HasSongs, Page.CanDelete, Page.UnsavedCount));
        Assert.Equal("Connect an iPhone or iPad with a USB cable and unlock it", Page.EmptyText);
        Assert.Equal("Your changes to 1 song are kept. They come back when you connect the same iPhone.", Page.SaveHint);

        // Another phone, which happens to use the same number for a song, does not get them.
        (_phone.Problem, _phone.Id) = (null, "other");
        await _model.RefreshPhoneAsync();
        Assert.Equal(("", false, 1), (Song("a").Genre, Page.CanSave, Page.UnsavedCount));

        // Swapped without a moment in between.
        _phone.Id = "phone";
        await _model.RefreshPhoneAsync();
        Assert.Equal(("Pop", true, 1), (Song("a").Genre, Page.CanSave, Page.UnsavedCount));
        await Page.SaveAsync();
        Assert.Equal(("Pop", 0), (_phone.Edits.Single().Change.Genre, Page.UnsavedCount));
    }

    [Fact]
    public async Task Songs_stay_in_their_rows_after_saving()
    {
        OnPhone("A - 1"); OnPhone("B - 2"); OnPhone("c", "X", "One");
        await ConnectAndFillAsync();
        await Page.SaveAsync();
        OnPhone("z", "Y", "Two");
        await Page.RefreshAsync();
        Assert.Equal(["z", "A - 1", "B - 2", "c"], Page.Songs.Select(s => s.Title));
    }

    [Fact]
    public async Task A_lost_phone_explains_why_saving_waits()
    {
        OnPhone("a", "X", "One"); OnPhone("b", "Y", "Two");
        await _model.RefreshPhoneAsync();
        Song("a").Genre = "Pop";
        await Page.RefreshAsync();
        _phone.Problem = new PhoneException(PhoneProblem.NotAnswering, "x");
        await _model.RefreshPhoneAsync();
        Assert.Equal((false, true, ""), (Page.CanSave, Page.IsWaiting, Page.Notice));
        Assert.Equal("Unlock the screen. If nothing happens in a few seconds, unplug the cable and plug it in again", Page.EmptyText);
        Assert.Equal("Plugged in, but not answering", _model.PhoneTitle);
        Assert.StartsWith("Can't send yet.", _model.SendHint);
        await Page.RefreshAsync();
        Assert.Equal((true, ""), (Page.IsWaiting, Page.Notice));

        // It goes on by itself, with the change still there.
        _phone.Problem = null;
        await _model.RefreshPhoneAsync();
        Assert.Equal((true, false, "Pop"), (Page.CanSave, Page.IsWaiting, Song("a").Genre));
        Assert.Null(_model.SendHint);
    }

    [Theory]
    [InlineData(@"USB\VID_05AC&PID_12A8\0000", true)]
    [InlineData(@"USB\VID_05AC&PID_12AB&MI_00\7&1", true)]
    [InlineData(@"USB\VID_05AC&PID_110A\1", false)]
    [InlineData(@"USB\VID_05AC&PID_12", false)]
    [InlineData(@"USB\VID_046D&PID_12A8\1", false)]
    public void Only_phones_and_tablets_count_as_plugged_in(string id, bool phone) => Assert.Equal(phone, AppleDevice.IsPhone(id));

    [Fact]
    public async Task The_tick_in_the_header_follows_the_selection()
    {
        OnPhone("a", "X", "One"); OnPhone("b", "Y", "Two"); OnPhone("c", "Y", "Two");
        await _model.RefreshPhoneAsync();
        Assert.Equal(false, Page.IsAllSelected);
        Page.SetSelection([Song("a")]);
        Assert.Null(Page.IsAllSelected);
        Page.SetSelection(Page.Songs);
        Assert.Equal(true, Page.IsAllSelected);
        Page.SetSelection([Song("a")]);
        Page.Filter["Artist"].Text = "X";
        Assert.Equal(true, Page.IsAllSelected);
    }

    [Fact]
    public async Task Refresh_reads_the_phone_again_and_keeps_unsaved_edits()
    {
        OnPhone("a", "X", "One"); OnPhone("b", "Y", "Two");
        await _model.RefreshPhoneAsync();
        Song("a").Genre = "Pop";
        _phone.Songs[1] = _phone.Songs[1] with { Title = "b2" };
        OnPhone("c", "Z", "Three");
        await Page.RefreshAsync();
        Assert.Equal(["a", "b2", "c"], Page.Songs.Select(s => s.Title).Order());
        Assert.Equal(("Pop", EditState.Edited), (Song("a").Genre, Song("a").State));
        Assert.Equal((NoticeKind.Success, "Up to date with the iPhone: 3 songs", true), (Page.NoticeKind, Page.Notice, Page.CanRefresh));
        _phone.Problem = new PhoneException(PhoneProblem.NoPhone, "x");
        await Page.RefreshAsync();
        Assert.Equal((true, true), (Page.IsWaiting, Page.CanRefresh));

        // Without changes nothing waits, so the failed refresh itself is reported until the phone is back.
        _phone.Problem = null;
        await _model.RefreshPhoneAsync();
        Page.SetSelection([Song("a")]);
        Page.RestoreCommand.Execute(null);
        _phone.Problem = new PhoneException(PhoneProblem.NoPhone, "x");
        await Page.RefreshAsync();
        Assert.Equal((false, NoticeKind.Error, true), (Page.IsWaiting, Page.NoticeKind, Page.CanRefresh));
        _phone.Problem = null;
        await _model.RefreshPhoneAsync();
        Assert.Equal("", Page.Notice);
    }

    [Fact]
    public async Task Nothing_is_sent_while_names_are_being_saved()
    {
        OnPhone("A - 1");
        await ConnectAndFillAsync();
        bool busy = false;
        _phone.OnEdit = _ => busy = _model.IsBusy && !_model.CanSend;
        await Page.SaveAsync();
        Assert.True(busy);
        Assert.False(_model.IsBusy);
    }

    [Fact]
    public async Task Genre_and_year_of_shown_songs_are_saved_together()
    {
        OnPhone("a", "X", "One"); OnPhone("b", "X", "One", canChange: false); OnPhone("c", "Y", "Two");
        await _model.RefreshPhoneAsync();
        Page.Filter["Artist"].LoadValues();
        Page.Filter["Artist"].Values[0].IsTicked = true;
        Page.SetSelection(Page.Songs.Where(s => s.IsShown));
        Page.Editor.Genre = "T-Pop";
        Page.Editor.Year = "2024";
        Page.Editor.Album = "Best";
        Assert.Equal("Save 2 shown to iPhone", Page.SaveText);
        await Page.SaveAsync();
        Assert.Equal(2, _phone.Edits.Count);
        Assert.All(_phone.Edits, e => Assert.Equal(("T-Pop", 2024, new SongGroup("X", "Best", "X")), (e.Change.Genre, e.Change.Year, e.Change.Group)));
        Assert.Equal(["", "T-Pop", "T-Pop"], _phone.Songs.Select(s => s.Genre).Order());
        Assert.All(Page.Songs, s => Assert.False(s.HasChanges));
    }

    [Fact]
    public async Task Hidden_edits_wait_until_they_are_shown()
    {
        OnPhone("a", "X", "One"); OnPhone("b", "Y", "Two");
        await _model.RefreshPhoneAsync();
        Song("a").Title = "a2"; Song("b").Title = "b2";
        Page.Filter["Title"].Text = "a2";
        await Page.SaveAsync();
        Assert.Equal([1L], _phone.Edits.Select(e => e.Song.Id));
        Page.Filter.Clear();
        Assert.Equal("Save 1 song to iPhone", Page.SaveText);
    }

    [Fact]
    public async Task Changing_the_genre_does_not_accept_a_doubtful_artist()
    {
        OnPhone("B OST - สอง"); OnPhone("A - หนึ่ง");
        await ConnectAndFillAsync();
        Page.SetSelection(Page.Songs);
        Page.Editor.Genre = "Pop";
        Assert.Equal((EditState.Check, EditState.Edited), (Song("B OST - สอง").State, Song("A - หนึ่ง").State));
        Song("B OST - สอง").Artist = "B";
        Assert.Equal(EditState.Edited, Song("B OST - สอง").State);
    }

    [Fact]
    public async Task Genre_can_not_be_emptied_or_spelled_in_two_ways()
    {
        OnPhone("a", "X", "One"); OnPhone("b", "Y", "Two");
        _phone.Songs[0] = _phone.Songs[0] with { Genre = "K-Pop" };
        _phone.Songs[1] = _phone.Songs[1] with { Genre = " " };
        await _model.RefreshPhoneAsync();
        Song("a").Genre = "";
        Assert.Equal("Enter a genre", Song("a").StateText);
        Page.SetSelection([Song("b")]);
        Page.Editor.Genre = "x"; Page.Editor.Genre = "";
        Assert.False(Song("b").HasChanges);
        Page.Editor.Genre = "k-pop";
        Assert.Equal("Spell as K-Pop", Song("b").StateText);
    }

    [Fact]
    public async Task Refreshing_does_not_hide_a_song_that_is_being_edited()
    {
        OnPhone("a", "X", "One"); OnPhone("b", "Y", "Two");
        await _model.RefreshPhoneAsync();
        Page.Filter["Artist"].Text = "X";
        Song("a").Artist = "Z";
        _phone.Problem = new PhoneException(PhoneProblem.NoPhone, "x");
        await _model.RefreshPhoneAsync();
        _phone.Problem = null;
        OnPhone("c", "X", "One"); OnPhone("d", "Q", "One");
        await _model.RefreshPhoneAsync();
        Assert.Equal(["a", "c"], Page.Songs.Where(s => s.IsShown).Select(s => s.Title).Order());
    }

    [Fact]
    public async Task An_old_result_goes_away_when_something_else_is_changed()
    {
        OnPhone("a", "X", "One"); OnPhone("b", "Y", "Two");
        await _model.RefreshPhoneAsync();
        Song("a").Genre = "Pop";
        await Page.SaveAsync();
        Assert.Equal("Saved 1 song and confirmed on the iPhone", Page.Notice);
        Song("b").Genre = "Pop";
        Assert.Equal("", Page.Notice);
    }

    [Fact]
    public async Task Only_selected_songs_are_deleted_and_only_after_a_yes()
    {
        OnPhone("A - 1"); OnPhone("b", "X", "One"); OnPhone("c", "Y", "Two");
        await _model.RefreshPhoneAsync();
        Assert.False(Page.CanDelete);
        await Page.DeleteAsync();
        Page.SetSelection([Song("b")]);
        await Page.DeleteAsync();
        Assert.Equal(3, _phone.Songs.Count);

        string heading = "", text = "";
        Page.ConfirmDelete = (h, t) => { (heading, text) = (h, t); return true; };
        await Page.DeleteAsync();
        Assert.Equal("Delete 1 song from the iPhone?", heading);
        Assert.Contains("\u2022 b\n", text);
        Assert.Equal(["A - 1", "c"], _phone.Songs.Select(s => s.Title));
        Assert.Equal(["A - 1", "c"], Page.Songs.Select(s => s.Title).Order());
        Assert.Equal((NoticeKind.Success, "Deleted 1 song from the iPhone"), (Page.NoticeKind, Page.Notice));
        Assert.Empty(_phone.Edits);
        Assert.False(Page.CanDelete);
    }

    [Fact]
    public async Task Deleting_many_songs_can_be_stopped_between_groups()
    {
        for (int i = 0; i < 45; i++) OnPhone($"song {i}", "X", "One");
        await _model.RefreshPhoneAsync();
        Page.ConfirmDelete = (_, _) => true;
        bool couldStop = false;
        _phone.OnDelete = _ => { couldStop = Page.CanStop && _model.IsBusy; Page.StopCommand.Execute(null); };
        Page.SetSelection(Page.Songs);
        await Page.DeleteAsync();
        Assert.True(couldStop);
        Assert.Equal((25, 25), (_phone.Songs.Count, Page.Songs.Count));
        Assert.Equal("Stopped. Deleted 20 songs, 25 still on the iPhone", Page.Notice);
        Assert.False(Page.CanStop || Page.IsSaving);
        Assert.All(Page.Songs, s => Assert.Equal(EditState.Unchanged, s.State));
    }

    [Fact]
    public async Task A_failed_deletion_shows_what_is_left_and_keeps_edits()
    {
        OnPhone("a", "X", "One"); OnPhone("b", "Y", "Two");
        await _model.RefreshPhoneAsync();
        Song("a").Genre = "Pop";
        Page.ConfirmDelete = (_, _) => true;
        _phone.OnDelete = _ => throw new PhoneException(PhoneProblem.Disconnected, "x");
        Page.SetSelection(Page.Songs);
        await Page.DeleteAsync();
        Assert.StartsWith("Confirmed 0 of 2 songs deleted: Lost the connection", Page.Notice);
        Assert.Equal((2, EditState.Edited, "Pop"), (Page.Songs.Count, Song("a").State, Song("a").Genre));
    }

    [Fact]
    public async Task Songs_from_the_phone_itself_are_left_alone()
    {
        OnPhone("A - bought"); OnPhone("b", "Y", "Two");
        _phone.Songs[0] = _phone.Songs[0] with { IsSynced = false };
        await _model.RefreshPhoneAsync();
        Assert.False(Page.CanFill);
        Page.SetSelection(Page.Songs);
        Assert.False(Page.Editor.CanEdit);
        Assert.Contains("came with your Apple Account", Page.Editor.LockedText);
        Assert.Equal((EditState.FromApple, "From Apple"), (Song("A - bought").State, Song("A - bought").StateText));
    }

    [Fact]
    public async Task Deleting_explains_what_only_the_Music_app_can_delete()
    {
        OnPhone("bought"); OnPhone("mine", "Y", "Two");
        _phone.Songs[0] = _phone.Songs[0] with { IsSynced = false, File = "" };
        await _model.RefreshPhoneAsync();
        string told = "", asked = "";
        Page.Tell = (_, text) => told = text;
        Page.ConfirmDelete = (_, text) => { asked = text; return true; };

        Page.SetSelection([Song("bought")]);
        Assert.True(Page.CanDelete);
        await Page.DeleteAsync();
        Assert.Contains("Delete from Library", told);
        Assert.Equal(("", 2), (asked, _phone.Songs.Count));

        Page.SetSelection(Page.Songs);
        await Page.DeleteAsync();
        Assert.Contains("1 song from your Apple Account will stay", asked);
        Assert.Equal("bought", Assert.Single(_phone.Songs).Title);
    }
}
