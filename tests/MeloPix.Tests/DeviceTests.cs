using MeloPix.Services;

namespace MeloPix.Tests;

// The name is shared by the whole window, so nothing else may run while it is another one.
[CollectionDefinition(nameof(DeviceTests), DisableParallelization = true)]
public class DeviceCollection;

[Collection(nameof(DeviceTests))]
public sealed class DeviceTests : IDisposable
{
    public void Dispose() => Device.Current.Is("iPhone");

    [Fact]
    public async Task An_iPad_is_called_an_iPad_everywhere()
    {
        var phone = new FakePhone { Kind = "iPad" };
        phone.Songs.Add(new PhoneSong(1, "A - b", "", "", 1000, "x") { CanChangeGroup = true });
        var model = new MainViewModel(phone);
        var told = new List<string>();
        model.PropertyChanged += (_, e) => told.Add(e.PropertyName!);
        await model.RefreshPhoneAsync();
        Assert.Contains("", told);
        Assert.Equal(("Send to iPad", "Save to iPad", "Songs on iPad"), (model.SendText, model.PhoneSongs.SaveText, Device.Current.SongsTab));
        Assert.Equal("The iPad has no artist for this song.", model.PhoneSongs.Songs[0].StateHelp);
        model.PhoneSongs.FillCommand.Execute(null);
        Assert.Equal("Save 1 song to iPad", model.PhoneSongs.SaveText);
        Assert.DoesNotContain("iPhone", model.PhoneSongs.Summary + model.PhoneSongs.SaveHint + Messages.Describe(new TimeoutException()));

        // Known from the error too, when the device can not be read yet.
        phone.Problem = new PhoneException(PhoneProblem.Locked, "x") { Device = "iPhone" };
        await model.RefreshPhoneAsync(retry: true);
        Assert.Equal(("The iPhone is locked. Unlock it, then try again", "Send to iPhone"), (model.PhoneDetail, model.SendText));
    }

    [Fact]
    public void The_name_stays_while_nothing_is_connected()
    {
        Assert.True(Device.Current.Is("iPod"));
        Assert.False(Device.Current.Is(null));
        Assert.Equal("iPod touch", Device.Name);
    }
}
