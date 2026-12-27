using System.Text;
using MeloPix.Services;

namespace MeloPix.Tests;

public class MainViewModelTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("MeloPixTests").FullName;
    private readonly FakePhone _phone = new();
    private readonly MainViewModel _model;

    public MainViewModelTests() => _model = new MainViewModel(_phone);

    public void Dispose() => Directory.Delete(_folder, true);

    private string Mp3(string title, string artist = "A", string album = "", uint track = 0, int frames = 383) =>
        TagTests.MakeMp3(_folder, $"{Guid.NewGuid():N}.mp3", f =>
        {
            f.Tag.Title = title;
            f.Tag.Performers = [artist];
            f.Tag.Album = album;
            f.Tag.Track = track;
        }, frames);

    private async Task Add(params string[] paths) => await _model.AddAsync(paths);
    private string[] Titles => _model.Songs.Select(s => s.Title).ToArray();
    private int[] Tracks => _model.Songs.Select(s => s.Track).ToArray();
    private SongItem Song(string title) => _model.Songs.Single(s => s.Title == title);

    [Fact]
    public async Task Dropped_folder_is_read_in_album_order()
    {
        Mp3("สาม", album: "X", track: 3); Mp3("หนึ่ง", album: "X", track: 1); Mp3("สอง", album: "X", track: 2);
        File.WriteAllText(Path.Combine(_folder, "cover.jpg"), "");
        File.WriteAllBytes(Path.Combine(_folder, "bad.mp3"), new byte[100]);
        await Add(_folder, Path.Combine(_folder, "cover.jpg"));
        Assert.Equal(["หนึ่ง", "สอง", "สาม"], Titles);
        Assert.Contains("bad.mp3", _model.Notice);
        Assert.Contains("Skipped 1 file that is not MP3", _model.Notice);
        await Add(_folder);
        Assert.Equal(3, _model.Songs.Count);
    }

    [Fact]
    public async Task Good_track_numbers_and_discs_are_kept()
    {
        await Add(Mp3("a", album: "X", track: 5), Mp3("b", album: "X", track: 9));
        Assert.Equal([5, 9], Tracks);
    }

    [Fact]
    public async Task Moving_a_row_renumbers_only_its_album()
    {
        await Add(Mp3("a", album: "X", track: 1), Mp3("b", album: "X", track: 2), Mp3("c", album: "X", track: 3), Mp3("z", album: "Y", track: 7));
        _model.SetSelection([Song("c")]);
        _model.MoveUpCommand.Execute(null);
        _model.MoveUpCommand.Execute(null);
        Assert.False(_model.MoveUpCommand.CanExecute(null));
        Assert.Equal(["c", "a", "b", "z"], Titles);
        Assert.Equal([1, 2, 3, 7], Tracks);
    }

    [Fact]
    public async Task Several_rows_can_be_dragged_together()
    {
        await Add(Mp3("a", album: "X", track: 1), Mp3("b", album: "X", track: 2), Mp3("c", album: "X", track: 3), Mp3("d", album: "X", track: 4));
        _model.MoveTo([Song("c"), Song("a")], 4);
        Assert.Equal(["b", "d", "a", "c"], Titles);
        _model.MoveTo([Song("d"), Song("a")], 0);
        Assert.Equal(["d", "a", "b", "c"], Titles);
        _model.MoveTo([Song("d"), Song("a")], 1); // dropped onto itself
        Assert.Equal(["d", "a", "b", "c"], Titles);
        Assert.Equal([1, 2, 3, 4], Tracks);
    }

    [Fact]
    public async Task Sorting_by_title_uses_number_order_and_keeps_numbers_from_the_files()
    {
        await Add(Mp3("ตอนที่ 10", album: "X", track: 1), Mp3("ตอนที่ 2", album: "X", track: 2));
        _model.SortBy("Title", false);
        Assert.Equal(["ตอนที่ 2", "ตอนที่ 10"], Titles);
        Assert.Equal([2, 1], Tracks);
        _model.SortBy("Track", false);
        Assert.Equal([1, 2], Tracks);
    }

    [Fact]
    public async Task Sorting_renumbers_an_album_that_had_no_numbers()
    {
        await Add(Mp3("ตอนที่ 10", album: "X"), Mp3("ตอนที่ 2", album: "X"), Mp3("ตอนที่ 3", album: "X"));
        _model.SortBy("Title", true);
        Assert.Equal(["ตอนที่ 10", "ตอนที่ 3", "ตอนที่ 2"], Titles);
        Assert.Equal([1, 2, 3], Tracks);
        // Sorting by the number itself must not number the rows again.
        _model.SortBy("Track", true);
        Assert.Equal([3, 2, 1], Tracks);
    }

    [Fact]
    public async Task Clear_all_asks_first_and_also_removes_hidden_songs()
    {
        await Add(Mp3("a", "A", "X", 1), Mp3("b", "B", "X", 2));
        _model.Filter["Artist"].Text = "A";
        _model.ClearAllCommand.Execute(null);
        Assert.Equal(2, _model.Songs.Count);
        string asked = "";
        _model.Confirm = text => { asked = text; return true; };
        _model.ClearAllCommand.Execute(null);
        Assert.Contains("all 2 songs", asked);
        Assert.Contains("1 song hidden by the filter", asked);
        Assert.Empty(_model.Songs);
        Assert.False(_model.Filter.IsActive);
        Assert.False(_model.ClearAllCommand.CanExecute(null));
        await Add(Mp3("c", "C", "X", 1));
        Assert.Single(_model.Songs);
    }

    [Fact]
    public async Task Choosing_a_language_keeps_what_the_user_typed()
    {
        await Add(TagTests.MakeOldMp3(_folder, "a.mp3", 932, "ドラえもん", "アニメ"), Mp3("b", "B", "X", 1));
        SongItem old = _model.Songs.Single(s => s.Info.HasOldText);
        _model.SetSelection([Song("b")]);
        Assert.False(_model.CanChooseLanguage);
        _model.SetSelection(_model.Songs);
        Assert.True(_model.CanChooseLanguage);
        Assert.Equal(TextLanguage.AsStored, _model.Language);
        old.Artist = "Anime";
        await _model.ReadAsAsync(TextLanguage.All.Single(l => l.Name == "Korean"));
        Assert.NotEqual("ドラえもん", old.Title);
        await _model.ReadAsAsync(TextLanguage.All.Single(l => l.Name == "Japanese"));
        Assert.Equal(("ドラえもん", "Anime", "Japanese"), (old.Title, old.Artist, _model.Language!.Name));
        Assert.Equal("b", Song("b").Title);
        old.Restore();
        Assert.Equal(("ドラえもん", "アニメ"), (old.Title, old.Artist));
    }

    [Fact]
    public async Task Lost_names_are_mentioned_and_progress_ends()
    {
        await Add(TagTests.MakeMp3(_folder, "Kal - เพลง.mp3", f => f.Tag.Title = "????"));
        Assert.Contains("1 song had names saved as \"????\"", _model.Notice);
        Assert.Equal("เพลง", _model.Songs[0].Title);
        Assert.False(_model.ShowsLoading);
        Assert.False(_model.IsLoading);
    }

    [Fact]
    public async Task Filtered_songs_are_edited_together_and_hidden_ones_are_left_alone()
    {
        await Add(Mp3("a", "Bird", "X", 1), Mp3("b", "Carabao", "Y", 1), Mp3("c", "bird thongchai", "Z", 1), Mp3("d", "Bird", "", 1));
        _model.SetSelection(_model.Songs);
        _model.Filter["Artist"].Text = "BIRD";
        Assert.Equal(["a", "c", "d"], _model.Songs.Where(s => s.IsShown).Select(s => s.Title).Order());
        Assert.Equal(3, _model.Editor.Songs.Count);
        Assert.Equal("Showing 3 of 4 songs", _model.CountText);
        Assert.Equal("Send 3 shown to iPhone", _model.SendText);
        _model.Editor.Artist = "เบิร์ด";
        _model.Editor.Year = "2530";
        _model.Editor.Genre = "Pop";
        // The rows no longer match, but stay until the filter changes.
        Assert.Equal(3, _model.Songs.Count(s => s.IsShown));
        Assert.All(_model.Songs.Where(s => s.Title != "b"), s => Assert.Equal(("เบิร์ด", 2530, "Pop"), (s.Artist, s.Year, s.Genre)));
        Assert.Equal(("Carabao", 0), (Song("b").Artist, Song("b").Year));
        _model.Filter.ClearCommand.Execute(null);
        Assert.All(_model.Songs, s => Assert.True(s.IsShown));
    }

    [Fact]
    public async Task Ticked_values_match_exactly_and_the_columns_narrow_each_other()
    {
        await Add(Mp3("a", "Bird", "X", 1), Mp3("b", "Bird Two", "X", 2), Mp3("c", "Bird", "Y", 1), Mp3("d", "Loso", "", 1));
        ColumnFilter artist = _model.Filter["Artist"], album = _model.Filter["Album"];
        artist.LoadValues();
        Assert.Equal([("Bird", 2), ("Bird Two", 1), ("Loso", 1)], artist.Values.Select(v => (v.Text, v.Count)));
        artist.Values[0].IsTicked = true;
        Assert.Equal(["a", "c"], _model.Songs.Where(s => s.IsShown).Select(s => s.Title).Order());
        album.LoadValues();
        Assert.Equal(["X", "Y"], album.Values.Select(v => v.Label));
        album.Values[1].IsTicked = true;
        Assert.Equal(["c"], _model.Songs.Where(s => s.IsShown).Select(s => s.Title));
        // Typing now only searches the list of values.
        artist.Text = "loso";
        Assert.Equal(["Loso"], artist.Values.Select(v => v.Text));
        Assert.Equal(["c"], _model.Songs.Where(s => s.IsShown).Select(s => s.Title));
        artist.ClearCommand.Execute(null);
        album.ClearCommand.Execute(null);
        Assert.False(_model.Filter.IsActive);
        Assert.Equal("(blank)", new FilterValue("", 1, false, _ => { }).Label);
    }

    [Fact]
    public async Task Removing_moving_and_adding_work_while_filtered()
    {
        await Add(Mp3("a", "A", "X", 1), Mp3("b", "B", "X", 2), Mp3("c", "A", "X", 3), Mp3("d", "B", "X", 4));
        _model.Filter["Artist"].Text = "A";
        _model.SetSelection([Song("a")]);
        Assert.False(_model.MoveUpCommand.CanExecute(null));
        _model.MoveDownCommand.Execute(null);
        Assert.Equal(["b", "c", "a", "d"], Titles);
        Assert.False(_model.MoveDownCommand.CanExecute(null));
        IEnumerable<SongItem> wanted = [];
        _model.SelectionWanted += s => wanted = s;
        _model.SetSelection([Song("c")]);
        _model.RemoveCommand.Execute(null);
        Assert.Equal(["b", "a", "d"], Titles);
        Assert.Equal(["a"], wanted.Select(s => s.Title));
        await Add(Mp3("e", "E", "Z", 1));
        Assert.False(_model.Filter.IsActive);
        Assert.True(Song("e").IsShown);
        _model.Filter["Title"].Text = "nothing like this";
        Assert.True(_model.Filter.IsEmpty);
        Assert.Equal("Send to iPhone", _model.SendText);
    }

    [Fact]
    public async Task Sorting_by_album_keeps_the_order_inside_each_album()
    {
        await Add(Mp3("b1", album: "B", track: 4), Mp3("b2", album: "B", track: 6), Mp3("a1", album: "A", track: 2));
        _model.SortBy("Album", true);
        Assert.Equal(["b1", "b2", "a1"], Titles);
        Assert.Equal([4, 6, 2], Tracks);
    }

    [Fact]
    public async Task Bulk_edit_changes_every_selected_song_and_restore_undoes_it()
    {
        await Add(Mp3("a", "A1", "X", 1), Mp3("b", "A2", "X", 2), Mp3("c", "A3", "X", 3));
        _model.SetSelection([Song("a"), Song("b")]);
        Assert.Equal("", _model.Editor.Artist);
        Assert.Equal("Mixed", _model.Editor.ArtistHint);
        _model.Editor.Artist = "ใหม่";
        _model.Editor.Year = "20x25";
        Assert.Equal(["ใหม่", "ใหม่", "A3"], _model.Songs.Select(s => s.Artist));
        Assert.Equal([2025, 2025, 0], _model.Songs.Select(s => s.Info.Year));
        _model.RestoreCommand.Execute(null);
        Assert.Equal(["A1", "A2", "A3"], _model.Songs.Select(s => s.Artist));
    }

    [Fact]
    public async Task Merging_makes_one_album_in_row_order()
    {
        await Add(Mp3("a", "A1", "X", 8), Mp3("b", "A2", "Y", 8), Mp3("c", "A3", "Z", 8));
        _model.SetSelection(_model.Songs);
        _model.MergeAlbumCommand.Execute(null);
        Assert.Single(_model.Songs.Select(s => (s.Info.GroupArtist, s.Album)).Distinct());
        Assert.Equal([1, 2, 3], Tracks);
        Assert.Equal(["A1", "A2", "A3"], _model.Songs.Select(s => s.Artist));
    }

    [Fact]
    public async Task Songs_continue_after_the_album_already_on_the_phone()
    {
        _phone.Songs.Add(new PhoneSong(1, "เก่า", "A", TagService.UnknownAlbum, 1000, "x") { AlbumArtist = "A", Track = 12 });
        await Add(Mp3("a"), Mp3("b"));
        Assert.Equal([1, 2], Tracks);
        await _model.RefreshPhoneAsync();
        Assert.Equal([13, 14], Tracks);
    }

    [Fact]
    public async Task Garbled_thai_is_fixed_at_once_and_can_be_undone()
    {
        await Add(TagTests.MakeOldMp3(_folder, "a.mp3", 874, "เพลงรัก", "ลาบานูน"), Mp3("b", "B", "X", 1));
        SongItem song = _model.Songs.Single(s => s.Info.HasOldText);
        Assert.Equal(("เพลงรัก", "ลาบานูน"), (song.Title, song.Artist));
        Assert.Equal(NameIssue.ThaiFixed, _model.NameIssue);
        Assert.StartsWith("Fixed Thai name: \"", _model.ThaiOffer);
        Assert.EndsWith("\" to \"เพลงรัก\"", _model.ThaiOffer);
        _model.SetSelection([song]);
        _model.RestoreCommand.Execute(null);
        Assert.Equal("เพลงรัก", song.Title);

        song.Artist = "พิมพ์เอง";
        _model.UndoThaiCommand.Execute(null);
        Assert.NotEqual("เพลงรัก", song.Title);
        Assert.Equal("พิมพ์เอง", song.Artist);
        Assert.Equal(NameIssue.ThaiFound, _model.NameIssue);
        Assert.StartsWith("1 song still has unreadable Thai names", _model.ThaiOffer);

        _model.FixThaiCommand.Execute(null);
        Assert.Equal(("เพลงรัก", "พิมพ์เอง", NameIssue.ThaiFixed), (song.Title, song.Artist, _model.NameIssue));
        _model.DismissThaiCommand.Execute(null);
        Assert.Equal(("", "เพลงรัก"), (_model.ThaiOffer, song.Title));
    }

    [Fact]
    public async Task Names_in_other_languages_are_not_turned_into_thai()
    {
        await Add(TagTests.MakeOldMp3(_folder, "a.mp3", 1251, "Калинка", "Хор"), TagTests.MakeOldMp3(_folder, "b.mp3", 949, "강남스타일", "싸이"), Mp3("c", "C", "X", 1));
        Assert.Equal(NameIssue.Unreadable, _model.NameIssue);
        Assert.StartsWith("2 songs have unreadable names, e.g. \"", _model.ThaiOffer);
        IReadOnlyList<SongItem> wanted = [];
        _model.SelectionWanted += songs => wanted = songs;
        _model.ShowUnreadableCommand.Execute(null);
        Assert.Equal(["a.mp3", "b.mp3"], wanted.Select(s => s.FileName));

        SongItem korean = wanted[1];
        _model.SetSelection([wanted[0]]);
        await _model.ReadAsAsync(TextLanguage.All.Single(l => l.Name == "Russian"));
        Assert.Contains("Калинка", Titles);
        Assert.StartsWith("1 song has an unreadable name", _model.ThaiOffer);
        // Typing the name is as good as choosing the language.
        (korean.Title, korean.Artist) = ("Gangnam Style", "PSY");
        _model.NumberWhereNeeded();
        Assert.Equal("", _model.ThaiOffer);
    }

    [Fact]
    public async Task Unclear_names_follow_the_other_songs()
    {
        string unclear = TagTests.MakeOldMp3(_folder, "a.mp3", 874, "ปวดหัว");
        await Add(unclear);
        Assert.Equal(NameIssue.Unreadable, _model.NameIssue);
        Songs_Clear();
        await Add(unclear, TagTests.MakeOldMp3(_folder, "b.mp3", 874, "เพลงหนึ่ง"), TagTests.MakeOldMp3(_folder, "c.mp3", 874, "เพลงสอง"), TagTests.MakeOldMp3(_folder, "d.mp3", 874, "เพลงสาม"));
        Assert.Contains("ปวดหัว", Titles);
        Assert.StartsWith("Fixed Thai names in 4 songs", _model.ThaiOffer);
        _model.UndoThaiCommand.Execute(null);
        Assert.StartsWith("4 songs still have", _model.ThaiOffer);
    }

    private void Songs_Clear()
    {
        _model.SetSelection(_model.Songs);
        _model.RemoveCommand.Execute(null);
    }

    [Fact]
    public async Task Songs_without_names_get_english_ones()
    {
        await Add(TagTests.MakeMp3(_folder, "x.mp3"), TagTests.MakeMp3(_folder, "y.mp3"));
        Assert.All(_model.Songs, s => Assert.Equal(("Unknown Artist", "Unknown Album"), (s.Artist, s.Album)));
        _model.SetSelection(_model.Songs);
        _model.Songs[0].Artist = "A";
        _model.MergeAlbumCommand.Execute(null);
        Assert.All(_model.Songs, s => Assert.Equal(("My Songs", "Various Artists"), (s.Album, s.AlbumArtist)));
    }

    [Fact]
    public async Task Undo_covers_every_song_not_confirmed_yet_and_leaves_confirmed_ones()
    {
        await Add(TagTests.MakeOldMp3(_folder, "a.mp3", 874, "เพลงหนึ่ง"));
        _model.DismissThaiCommand.Execute(null);
        await Add(TagTests.MakeOldMp3(_folder, "b.mp3", 874, "เพลงสอง"));
        await Add(TagTests.MakeOldMp3(_folder, "c.mp3", 874, "เพลงสาม"));
        Assert.StartsWith("Fixed Thai names in 2 songs, e.g. \"", _model.ThaiOffer);
        _model.SetSelection([Song("เพลงสาม")]);
        _model.RemoveCommand.Execute(null);
        Assert.StartsWith("Fixed Thai name: \"", _model.ThaiOffer);
        _model.UndoThaiCommand.Execute(null);
        Assert.Contains("เพลงหนึ่ง", Titles);
        Assert.DoesNotContain("เพลงสอง", Titles);
    }

    [Fact]
    public async Task Sending_skips_duplicates_and_locks_sent_rows()
    {
        _phone.Songs.Add(new PhoneSong(1, "มีแล้ว", "A", "", 10_004, "x"));
        await Add(Mp3("มีแล้ว"), Mp3("ใหม่"));
        Assert.False(_model.CanSend);
        await _model.RefreshPhoneAsync();
        Assert.Equal(SongStatus.Duplicate, Song("มีแล้ว").Status);
        Assert.Equal("Send 1 song to iPhone", _model.SendText);
        await _model.SendAsync();
        Assert.Equal(SongStatus.Sent, Song("ใหม่").Status);
        Assert.Equal(NoticeKind.Success, _model.NoticeKind);
        Song("ใหม่").Title = "แก้";
        Assert.Contains("ใหม่", Titles);
        Assert.False(_model.CanSend);
        _model.ClearSentCommand.Execute(null);
        Assert.Equal(["มีแล้ว"], Titles);
    }

    [Fact]
    public async Task Failed_songs_can_be_sent_again()
    {
        await Add(Mp3("a"));
        await _model.RefreshPhoneAsync();
        _phone.OnSend = n => n == 1 ? new SendOutcome([false], [], new PhoneException(PhoneProblem.Disconnected, "gone")) : null;
        await _model.SendAsync();
        Assert.Equal((SongStatus.Failed, NoticeKind.Error), (_model.Songs[0].Status, _model.NoticeKind));
        Assert.Contains("Lost the connection", _model.Notice);
        Assert.True(_model.CanSend);
        await _model.SendAsync();
        Assert.Equal(SongStatus.Sent, _model.Songs[0].Status);
    }

    [Fact]
    public async Task A_stopped_send_leaves_the_rest_ready_to_continue()
    {
        await Add(Enumerable.Range(1, TransferService.GroupSize + 3).Select(i => Mp3($"s{i:00}", "A", "X", (uint)i)).ToArray());
        await _model.RefreshPhoneAsync();
        Assert.False(_model.StopCommand.CanExecute(null));
        _phone.OnSend = n => { if (n == 1) _model.Stop(); return null; };
        await _model.SendAsync();
        Assert.Equal(TransferService.GroupSize, _model.Songs.Count(s => s.Status == SongStatus.Sent));
        Assert.Equal(3, _model.Songs.Count(s => s.Status == SongStatus.Ready));
        Assert.StartsWith($"Stopped. Sent {TransferService.GroupSize} songs, 3 not sent yet", _model.Notice);
        await _model.SendAsync();
        Assert.All(_model.Songs, s => Assert.Equal(SongStatus.Sent, s.Status));
        Assert.Equal(TransferService.GroupSize + 3, _phone.Songs.Count);
    }

    [Fact]
    public async Task Undo_and_redo_cover_adding_typing_moving_and_removing()
    {
        await Add(Mp3("a", "A", "X", 1), Mp3("b", "A", "X", 2), Mp3("c", "A", "X", 3));
        Assert.False(_model.HasUnsentChanges);
        void Undo() => _model.UndoCommand.Execute(null);

        _model.SetSelection(_model.Songs.Take(2).ToList());
        foreach (string typed in new[] { "J", "Ja", "Jazz" }) _model.Editor.Genre = typed;
        _model.NumberWhereNeeded();
        Assert.Contains("edit 2 songs", _model.UndoHint);
        Assert.True(_model.HasUnsentChanges);
        _model.MoveTo([Song("c")], 0);
        Assert.Equal(["c", "a", "b"], Titles);
        _model.SetSelection([Song("a")]);
        _model.RemoveCommand.Execute(null);

        Undo();
        Assert.Equal(["c", "a", "b"], Titles);
        Assert.Equal(["a"], _model.Selected.Select(s => s.Title));
        Undo();
        Assert.Equal((["a", "b", "c"], [1, 2, 3]), (Titles, Tracks), new Both());
        // All keystrokes in one field are one step.
        Undo();
        Assert.All(_model.Songs, s => Assert.Equal("", s.Genre));
        Assert.False(_model.HasUnsentChanges);
        Undo();
        Assert.Empty(_model.Songs);
        Assert.False(_model.CanUndo);

        for (int i = 0; i < 4; i++) _model.RedoCommand.Execute(null);
        Assert.Equal(["c", "b"], Titles);
        Assert.Equal("Jazz", Song("b").Genre);
        Assert.False(_model.RedoCommand.CanExecute(null));
    }

    private sealed class Both : IEqualityComparer<(string[], int[])>
    {
        public bool Equals((string[], int[]) x, (string[], int[]) y) => x.Item1.SequenceEqual(y.Item1) && x.Item2.SequenceEqual(y.Item2);
        public int GetHashCode((string[], int[]) value) => 0;
    }

    [Fact]
    public async Task Undo_brings_back_a_cleared_list_and_a_chosen_language_but_not_what_was_sent()
    {
        await Add(TagTests.MakeOldMp3(_folder, "a.mp3", 1251, "Калинка", "Хор"), Mp3("b"));
        SongItem old = _model.Songs.Single(s => s.FileName == "a.mp3");
        string stored = old.Title;
        _model.SetSelection([old]);
        await _model.ReadAsAsync(TextLanguage.All.Single(l => l.Name == "Russian"));
        Assert.True(_model.HasUnsentChanges);
        _model.Confirm = _ => true;
        _model.ClearAllCommand.Execute(null);
        Assert.True(_model.ShowsUndo);
        _model.UndoCommand.Execute(null);
        Assert.Contains("Калинка", Titles);
        _model.UndoCommand.Execute(null);
        Assert.Contains(stored, Titles);
        Assert.Equal(NameIssue.Unreadable, _model.NameIssue);

        Song("b").Title = "bb";
        await _model.RefreshPhoneAsync();
        await _model.SendAsync();
        Assert.False(_model.CanUndo);
        Assert.False(_model.HasUnsentChanges);
    }

    [Fact]
    public async Task One_album_name_typed_for_several_artists_makes_one_album()
    {
        await Add(Mp3("a", "A", "X", 1), Mp3("b", "B", "Y", 1), Mp3("c", "C", "Z", 1), Mp3("d", "D", "Wedding", 1));
        _model.SetSelection([Song("a"), Song("b")]);
        _model.Editor.Album = "Wedding";
        _model.NumberWhereNeeded();
        Assert.Equal(["Various Artists", "Various Artists", "", ""], _model.Songs.OrderBy(s => s.Title).Select(s => s.AlbumArtist));
        Assert.Equal(new HashSet<int> { 1, 2 }, new[] { Song("a").Track, Song("b").Track }.ToHashSet());
        Assert.Contains("Music then shows one album", _model.Notice);
        // A song that joins later, typed in the table.
        Song("c").Album = "Wedding";
        _model.NumberWhereNeeded();
        Assert.Equal(("Various Artists", 3), (Song("c").AlbumArtist, _model.Songs.Where(s => s.AlbumArtist != "").Select(s => s.Track).Distinct().Count()));
        // Undoing it is a step of its own, and the name stays.
        _model.UndoCommand.Execute(null);
        Assert.Equal(("Wedding", ""), (Song("c").Album, Song("c").AlbumArtist));
        _model.NumberWhereNeeded();
        Assert.Equal("", Song("c").AlbumArtist);
    }

    [Fact]
    public async Task Typed_album_artists_and_one_artists_album_are_left_alone()
    {
        await Add(Mp3("a", "A", "X", 1), Mp3("b", "A", "Y", 1), Mp3("c", "C", "Z", 1));
        _model.SetSelection([Song("a"), Song("b")]);
        _model.Editor.Album = "Best";
        _model.NumberWhereNeeded();
        Assert.All(_model.Songs, s => Assert.Equal("", s.AlbumArtist));
        _model.SetSelection([Song("c")]);
        _model.Editor.AlbumArtist = "Choir";
        _model.Editor.Album = "Best";
        _model.NumberWhereNeeded();
        Assert.Equal("Choir", Song("c").AlbumArtist);
    }

    [Fact]
    public async Task Skipped_files_and_duplicates_are_counted()
    {
        string music = Directory.CreateDirectory(Path.Combine(_folder, "music")).FullName;
        foreach (string name in new[] { "a.mp3", "b.mp3" }) TagTests.MakeMp3(music, name, f => { f.Tag.Title = "Same"; f.Tag.Performers = ["A"]; });
        foreach (string name in new[] { "x.m4a", "y.WAV", "cover.jpg" }) File.WriteAllText(Path.Combine(music, name), "");
        await Add(music);
        Assert.Equal("Added 2 songs · 1 duplicate won't be sent · Skipped 2 files that are not MP3 (.m4a, .wav)", _model.Notice);
        Assert.StartsWith("2 songs · 1 duplicate · ", _model.CountText);
        await _model.RefreshPhoneAsync();
        await _model.SendAsync();
        _phone.Songs.Clear();
        await _model.RefreshPhoneAsync(retry: true);
        Assert.Equal([SongStatus.Sent, SongStatus.Duplicate], _model.Songs.Select(s => s.Status));
    }

    [Fact]
    public async Task Songs_left_after_an_interruption_keep_their_place()
    {
        // One at a time: together they would be sorted by their random file names.
        await Add(Mp3("a")); await Add(Mp3("b")); await Add(Mp3("c"));
        await _model.RefreshPhoneAsync();
        _phone.OnSend = n =>
        {
            if (n > 1) return null;
            _phone.Songs.Add(new PhoneSong(2, "b", "A", TagService.UnknownAlbum, 10_004, "x") { AlbumArtist = "A", Track = 2 });
            return new SendOutcome([false, true, false], [], new PhoneException(PhoneProblem.Disconnected, "gone"));
        };
        await _model.SendAsync();
        Assert.Equal([1, 2, 3], Tracks);
        await _model.SendAsync();
        Assert.Equal([1, 3], _phone.Sends[1].Select(s => s.Track));
    }

    [Fact]
    public async Task Pattern_changes_the_title_on_the_phone_only()
    {
        await _model.RefreshPhoneAsync();
        await Add(Mp3("b", artist: "Z", album: "X", track: 1));
        _model.Pattern = "Title / Artist";
        Assert.Contains("b / Z", _model.PatternHint);
        await _model.SendAsync();
        Assert.Equal("b / Z", _phone.Songs.Single().Title);
        Assert.Equal(["b"], Titles);

        _model.ClearSentCommand.Execute(null);
        await Add(Mp3("b", artist: "Z", album: "X", track: 1));
        Assert.Equal(SongStatus.Duplicate, _model.Songs[0].Status);
    }

    [Fact]
    public async Task Pattern_without_the_title_blocks_sending()
    {
        await _model.RefreshPhoneAsync();
        await Add(Mp3("a"));
        Assert.True(_model.CanSend);
        _model.Pattern = "Artist";
        Assert.False(_model.CanSend);
        Assert.True(_model.HasPatternProblem);
    }

    [Fact]
    public async Task Albums_get_different_colours_and_keep_them_while_renamed()
    {
        await Add(Mp3("a", album: "X"), Mp3("b", album: "X"), Mp3("c", album: "Y"));
        int x = Song("a").AlbumColour, y = Song("c").AlbumColour;
        Assert.Equal(x, Song("b").AlbumColour);
        Assert.NotEqual(x, y);
        Song("c").Album = "Yy";
        Assert.Equal(y, Song("c").AlbumColour);
    }

    [Fact]
    public async Task Unplugging_and_plugging_in_again_is_noticed()
    {
        await _model.RefreshPhoneAsync();
        Assert.Equal(PhoneState.Ready, _model.PhoneState);
        _phone.Problem = new PhoneException(PhoneProblem.NoPhone, "none");
        await _model.RefreshPhoneAsync();
        Assert.Equal(PhoneState.Problem, _model.PhoneState);
        _phone.Problem = null;
        await _model.RefreshPhoneAsync();
        Assert.Equal(PhoneState.Ready, _model.PhoneState);
    }
}
