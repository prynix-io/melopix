using MeloPix.Services;

namespace MeloPix.Tests;

public class GenreTests
{
    [Fact]
    public void Genres_in_use_come_first_and_are_listed_once()
    {
        IReadOnlyList<GenreChoice> all = Genres.Choices(["Kpop", " ", "Rock", "kpop", ""], ["rock", "Molam"]);
        Assert.Equal(["Kpop", "Rock"], all.Where(c => c.Group.StartsWith("Already on")).Select(c => c.Name));
        Assert.Equal(["Molam"], all.Where(c => c.Group == "In this list").Select(c => c.Name));
        Assert.DoesNotContain(all, c => c.Name == "K-Pop");
        Assert.Contains(all, c => c is { Name: "Thai Pop", Group: "Common genres" });
        Assert.Equal(all.Count, all.Select(c => c.Name).Distinct(PhoneNames.SameGroup).Count());
    }

    [Theory]
    [InlineData("kp", "K-Pop")]
    [InlineData("k-p", "K-Pop")]
    [InlineData("hip hop", "Hip-Hop/Rap")]
    [InlineData("rap", "Hip-Hop/Rap")]
    public void Typing_a_part_finds_the_genre(string text, string found) =>
        Assert.Equal([found], Genres.Matching(Genres.Choices([], []), text).Select(c => c.Name));

    [Theory]
    [InlineData("k-pop", "K-Pop")]
    [InlineData("ROCK", "Rock")]
    [InlineData("Shoegaze", "Shoegaze")]
    [InlineData("Ro", "Ro")]
    [InlineData("", "")]
    public void The_listed_spelling_is_used(string typed, string kept) => Assert.Equal(kept, Genres.Spelled(Genres.Choices([], []), typed));

    [Fact]
    public async Task Both_tabs_offer_what_is_on_the_phone_but_not_what_is_being_typed()
    {
        var phone = new FakePhone();
        phone.Songs.Add(new PhoneSong(1, "a", "X", "One", 1000, "x") { Genre = "Lo-fi" });
        phone.Songs.Add(new PhoneSong(2, "b", "Y", "Two", 1000, "x"));
        phone.Songs.Add(new PhoneSong(3, "c", "Y", "Two", 1000, "x"));
        var model = new MainViewModel(phone);
        await model.RefreshPhoneAsync();
        PhoneSongsViewModel page = model.PhoneSongs;
        page.Songs.Single(s => s.Title == "c").Genre = "City Pop";
        page.SetSelection([page.Songs.Single(s => s.Title == "b")]);
        page.Editor.Genre = "Lo";
        IReadOnlyList<GenreChoice> choices = page.Editor.GenreChoices();
        Assert.Equal(["Lo-fi", "City Pop"], choices.Take(2).Select(c => c.Name));
        Assert.DoesNotContain(choices, c => c.Name == "Lo");
        Assert.Equal("Lo-fi", model.Editor.GenreChoices()[0].Name);
    }
}
