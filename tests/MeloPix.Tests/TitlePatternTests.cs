using MeloPix.Services;

namespace MeloPix.Tests;

public class TitlePatternTests
{
    private static readonly SongInfo Song = new("x.mp3") { Title = "เกินต้าน", Artist = "PiXXiE", Album = "ชุดแรก", Track = 3, Year = 2024 };

    [Theory]
    [InlineData("Title", "เกินต้าน")]
    [InlineData("Artist - Title", "PiXXiE - เกินต้าน")]
    [InlineData("Track Artist - Title", "03 PiXXiE - เกินต้าน")]
    [InlineData("Title (Artist)", "เกินต้าน (PiXXiE)")]
    [InlineData("[Album] Title Year", "[ชุดแรก] เกินต้าน 2024")]
    [InlineData("Album Artist: Title", "PiXXiE: เกินต้าน")]
    public void Fields_are_filled_in(string pattern, string expected) => Assert.Equal(expected, TitlePattern.Apply(pattern, Song));

    [Theory]
    [InlineData("Artist - Title", "เกินต้าน")]
    [InlineData("Title - Artist", "เกินต้าน")]
    [InlineData("Title (Artist)", "เกินต้าน")]
    [InlineData("Track Artist - Title", "เกินต้าน")]
    public void Unknown_fields_leave_no_separator_behind(string pattern, string expected) =>
        Assert.Equal(expected, TitlePattern.Apply(pattern, Song with { Artist = TagService.UnknownArtist, Track = 0 }));

    [Fact]
    public void Artist_already_in_the_title_is_not_doubled() =>
        Assert.Equal("PiXXiE - เกินต้าน", TitlePattern.Apply("Artist - Title", Song with { Title = "pixxie - เกินต้าน" }));

    [Theory]
    [InlineData("Artist", false)]
    [InlineData("", false)]
    [InlineData("Track. Title", true)]
    public void Pattern_needs_the_title(string pattern, bool valid) => Assert.Equal(valid, TitlePattern.IsValid(pattern));

    [Theory]
    [InlineData("ศิลปิน - ชื่อเพลง", "Artist - Title")]
    [InlineData("แทร็ก. ชื่อเพลง (ศิลปินของอัลบั้ม)", "Track. Title (Album Artist)")]
    [InlineData("Album - Title", "Album - Title")]
    public void Pattern_saved_by_the_thai_version_still_works(string saved, string english)
    {
        Assert.Equal(english, TitlePattern.ToEnglish(saved));
        Assert.True(TitlePattern.IsValid(english));
    }

    [Fact]
    public void Field_names_ignore_case_but_must_be_whole_words()
    {
        Assert.Equal("PiXXiE - เกินต้าน", TitlePattern.Apply("artist - title", Song));
        Assert.False(TitlePattern.IsValid("Subtitle"));
        Assert.Equal("เกินต้าน Yearly", TitlePattern.Apply("Title Yearly", Song));
    }
}
