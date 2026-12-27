using System.Text;
using MeloPix.Services;

namespace MeloPix.Tests;

public class TagTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("MeloPixTests").FullName;

    public void Dispose() => Directory.Delete(_folder, true);

    internal static string MakeMp3(string folder, string name, Action<TagLib.File>? tag = null, int frames = 383)
    {
        string path = Path.Combine(folder, name);
        byte[] frame = new byte[417];
        frame[0] = 0xFF; frame[1] = 0xFB; frame[2] = 0x90;
        using (FileStream stream = File.Create(path))
            for (int i = 0; i < frames; i++) stream.Write(frame);
        if (tag is not null)
        {
            using var file = TagLib.File.Create(path);
            tag(file);
            file.Save();
        }
        return path;
    }

    [Theory]
    [InlineData("เพลงรัก")]
    [InlineData("ลาบานูน - เชือกวิเศษ (Live)")]
    [InlineData("ก้อนหินก้อนนั้น 2")]
    [InlineData("The Background feat. แนน")]
    [InlineData("เซน The Star 6")]
    public void Garbled_thai_is_repaired(string original)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        string fromThaiCodePage = Encoding.Latin1.GetString(Encoding.GetEncoding(874).GetBytes(original));
        string fromUtf8 = Encoding.Latin1.GetString(Encoding.UTF8.GetBytes(original));
        string fromUtf8Western = Encoding.GetEncoding(1252).GetString(Encoding.UTF8.GetBytes(original));
        Assert.Equal(original, ThaiText.Repair(fromThaiCodePage));
        Assert.Equal(original, ThaiText.Repair(fromUtf8));
        Assert.Equal(original, ThaiText.Repair(fromUtf8Western));
    }

    [Theory]
    [InlineData(1251, "Калинка|Подмосковные вечера|Группа крови|Владимир Высоцкий|АЛЛА ПУГАЧЁВА|КАТЮША")]
    [InlineData(1253, "Ζορμπάς|Μίκης Θεοδωράκης|ΝΑΝΑ ΜΟΥΣΧΟΥΡΗ")]
    [InlineData(949, "소녀시대|강남스타일|아리랑|봄날|벚꽃 엔딩")]
    [InlineData(936, "月亮代表我的心|邓丽君|朋友|青花瓷|周杰伦")]
    [InlineData(950, "月亮代表我的心|鄧麗君|甜蜜蜜|海闊天空")]
    [InlineData(932, "さくら|宇多田ヒカル|津軽海峡")]
    [InlineData(1256, "حبيبي|أم كلثوم|فيروز|عمرو دياب")]
    [InlineData(1252, "ÀÇÃO|ÅÄÖ|MÖTLEY CRÜE|Sæglópur|ÉTÉ")]
    public void Other_languages_are_not_taken_for_thai(int codePage, string names)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Assert.All(names.Split('|'), n => Assert.Null(ThaiText.Repair(Encoding.Latin1.GetString(Encoding.GetEncoding(codePage).GetBytes(n)))));
    }

    [Fact]
    public void Names_of_one_song_are_judged_together()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        string Old(string thai) => Encoding.Latin1.GetString(Encoding.GetEncoding(874).GetBytes(thai));
        SongInfo song = new("a.mp3") { Title = Old("กอด"), Artist = Old("ลาบานูน"), Album = "Beyoncé" };
        Assert.Null(ThaiText.Repair(song.Title));
        Assert.Equal(("กอด", "ลาบานูน", "Beyoncé"), ThaiText.Repair(song) is { } fixedSong ? (fixedSong.Title, fixedSong.Artist, fixedSong.Album) : default);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Plain English")]
    [InlineData("เพลงรัก")]
    [InlineData("Beyoncé")]
    [InlineData("Motörhead")]
    [InlineData("Déjà Vu")]
    [InlineData("Sigur Rós – Ágætis byrjun")]
    [InlineData("BABYMONSTER - ‘FOREVER’")]
    [InlineData("東京")]
    public void Good_text_is_left_alone(string text) => Assert.Null(ThaiText.Repair(text));

    [Theory]
    [InlineData("ลาบานูน - เชือกวิเศษ", "ลาบานูน", "เชือกวิเศษ", 0)]
    [InlineData("03 - เชือกวิเศษ", null, "เชือกวิเศษ", 3)]
    [InlineData("03. ลาบานูน - เชือกวิเศษ", "ลาบานูน", "เชือกวิเศษ", 3)]
    [InlineData("12 Song", null, "Song", 12)]
    [InlineData("7 Years", null, "7 Years", 0)]
    [InlineData("1999", null, "1999", 0)]
    [InlineData("99", null, "99", 0)]
    [InlineData("AC-DC", null, "AC-DC", 0)]
    public void File_names_are_understood(string name, string? artist, string title, int track) =>
        Assert.Equal((artist, title, track), TagService.ParseFileName(name));

    /// <summary>Writes names the way old programs did: raw bytes, with nothing that says what language they are.</summary>
    internal static string MakeOldMp3(string folder, string name, int codePage, string title, string artist = "", string album = "")
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Encoding encoding = codePage == 65001 ? new UTF8Encoding(false) : Encoding.GetEncoding(codePage);
        return MakeMp3(folder, name, f =>
        {
            var tag = (TagLib.Id3v2.Tag)f.GetTag(TagLib.TagTypes.Id3v2, true);
            tag.Version = 3;
            foreach ((string id, string text) in new[] { ("TIT2", title), ("TPE1", artist), ("TALB", album) })
                if (text != "") tag.AddFrame(new TagLib.Id3v2.TextInformationFrame(id, TagLib.StringType.Latin1) { Text = [Encoding.Latin1.GetString(encoding.GetBytes(text))] });
        });
    }

    [Theory]
    [InlineData("Thai", "เชือกวิเศษ")]
    [InlineData("Japanese", "ドラえもんのうた")]
    [InlineData("Korean", "소녀시대")]
    [InlineData("Chinese (Simplified)", "月亮代表我的心")]
    [InlineData("Chinese (Traditional)", "城市獵人")]
    [InlineData("Russian", "Катюша")]
    [InlineData("Greek", "Ζορμπάς")]
    [InlineData("Arabic", "حبيبي")]
    public void Old_names_can_be_read_in_the_chosen_language(string language, string title)
    {
        TextLanguage chosen = TextLanguage.All.Single(l => l.Name == language);
        string path = MakeOldMp3(_folder, "a.mp3", chosen.CodePage, title);
        SongInfo stored = TagService.Read(path);
        Assert.True(stored.HasOldText);
        Assert.NotEqual(title, stored.Title);
        Assert.Equal(title, TagService.Read(path, chosen).Title);
    }

    [Theory]
    [InlineData("เชือกวิเศษ")]
    [InlineData("ドラえもん")]
    [InlineData("소녀시대 – Gee")]
    [InlineData("Beyoncé")]
    public void Utf8_and_unicode_names_need_no_choice(string title)
    {
        Assert.Equal((title, false), (TagService.Read(MakeOldMp3(_folder, "a.mp3", 65001, title)) is var a ? (a.Title, a.HasOldText) : default));
        SongInfo unicode = TagService.Read(MakeMp3(_folder, "b.mp3", f => f.Tag.Title = title), TextLanguage.All[2]);
        if (title != "Beyoncé") Assert.Equal(title, unicode.Title);
    }

    // What the user's files hold.
    [Fact]
    public void Names_lost_as_question_marks_come_from_the_file_name()
    {
        SongInfo both = TagService.Read(MakeMp3(_folder, "Kal - ฝากความยินดี.mp3", f => { f.Tag.Title = "????????????"; f.Tag.Performers = ["Clash"]; f.Tag.Album = "?????? ?????"; }));
        Assert.Equal(("ฝากความยินดี", "Clash", TagService.UnknownAlbum, true), (both.Title, both.Artist, both.Album, both.HadLostText));
        SongInfo artist = TagService.Read(MakeMp3(_folder, "เต้น - อย่าเหงา.mp3", f => { f.Tag.Title = "x"; f.Tag.Performers = ["???? ????????"]; f.Tag.Album = "Calling Love ???????????"; }));
        Assert.Equal(("x", "เต้น", "Calling Love"), (artist.Title, artist.Artist, artist.Album));
        SongInfo real = TagService.Read(MakeMp3(_folder, "c.mp3", f => { f.Tag.Title = "What???"; f.Tag.Performers = ["?"]; }));
        Assert.Equal(("What???", "?", false), (real.Title, real.Artist, real.HadLostText));
    }

    [Fact]
    public void Untagged_file_uses_its_name()
    {
        SongInfo song = TagService.Read(MakeMp3(_folder, "02 ศิลปิน - เพลง.mp3"));
        Assert.Equal(("เพลง", "ศิลปิน", TagService.UnknownAlbum, 2), (song.Title, song.Artist, song.Album, song.Track));
        Assert.InRange(song.Duration.TotalSeconds, 9.9, 10.1);
    }

    [Fact]
    public void Edited_tags_go_to_a_copy_and_the_original_stays_identical()
    {
        string path = MakeMp3(_folder, "a.mp3", f => { f.GetTag(TagLib.TagTypes.Id3v1, true); f.Tag.Title = "old"; f.Tag.Performers = ["old"]; });
        byte[] before = File.ReadAllBytes(path);
        OutgoingSong copy = TagService.PrepareCopy(
            TagService.Read(path) with { Title = "ชื่อใหม่", Artist = "ศิลปิน/สอง", Album = "", AlbumArtist = "รวม", Track = 7, Disc = 2, Year = 2024, Genre = "ลูกทุ่ง" }, _folder);
        Assert.Equal(before, File.ReadAllBytes(path));
        SongInfo read = TagService.Read(copy.Path);
        Assert.Equal(("ชื่อใหม่", "ศิลปิน/สอง", TagService.UnknownAlbum, "รวม"), (read.Title, read.Artist, read.Album, read.AlbumArtist));
        Assert.Equal((7, 2, 2024, "ลูกทุ่ง"), (read.Track, read.Disc, read.Year, read.Genre));
        Assert.Equal((7, 2, "รวม"), (copy.Track, copy.Disc, copy.AlbumArtist));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public void Slash_in_an_artist_name_survives(byte version)
    {
        string path = MakeMp3(_folder, "acdc.mp3", f =>
        {
            ((TagLib.Id3v2.Tag)f.GetTag(TagLib.TagTypes.Id3v2, true)).Version = version;
            f.Tag.Title = "T";
            f.Tag.Performers = ["AC/DC"];
        });
        Assert.Equal("AC/DC", TagService.Read(path).Artist);
    }

    [Fact]
    public void Broken_file_is_reported()
    {
        string path = Path.Combine(_folder, "broken.mp3");
        File.WriteAllBytes(path, new byte[5000]);
        Assert.Throws<InvalidDataException>(() => TagService.Read(path));
    }
}
