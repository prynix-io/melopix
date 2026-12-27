using System.Text;
using MeloPix.Services;

namespace MeloPix.Tests;

public sealed class ReleaseTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("MeloPixTests").FullName;
    public void Dispose() => Directory.Delete(_folder, true);

    [Fact]
    public void Data_kept_under_the_first_name_moves_along_once()
    {
        string old = Directory.CreateDirectory(Path.Combine(_folder, "IphoneTransfer")).FullName;
        File.WriteAllText(Path.Combine(old, "photo-names.json"), "names");
        string found = DataFolder.Find(_folder);
        Assert.Equal(Path.Combine(_folder, "MeloPix"), found);
        Assert.Equal("names", File.ReadAllText(Path.Combine(found, "photo-names.json")));
        Assert.False(Directory.Exists(old));

        // A folder that is there already is never replaced.
        Directory.CreateDirectory(old);
        File.WriteAllText(Path.Combine(old, "photo-names.json"), "other");
        Assert.Equal(found, DataFolder.Find(_folder));
        Assert.Equal("names", File.ReadAllText(Path.Combine(found, "photo-names.json")));
    }

    [Fact]
    public void Data_that_cannot_be_moved_is_used_where_it_is()
    {
        string old = Directory.CreateDirectory(Path.Combine(_folder, "IphoneTransfer")).FullName;
        using (File.Create(Path.Combine(old, "log.txt"))) Assert.Equal(old, DataFolder.Find(_folder));
        Assert.True(File.Exists(Path.Combine(old, "log.txt")));
    }

    [Fact]
    public void A_new_user_starts_with_the_new_name() => Assert.Equal(Path.Combine(_folder, "MeloPix"), DataFolder.Find(_folder));

    [Fact]
    public void Support_pages_without_an_address_get_no_button()
    {
        Assert.Equal([new Link("B", "https://b.example")], Links.Ready(("A", null), ("B", "https://b.example"), ("C", " ")));
        Assert.All(Links.Support.Concat(Links.Help), l => Assert.StartsWith("https://", l.Address));
    }

    [Fact]
    public void Every_license_is_inside_the_program()
    {
        Assert.All(AboutWindow.Licenses, l => Assert.True(AboutWindow.Read(l).Length > 1000));
        Assert.Contains("GNU GENERAL PUBLIC LICENSE", AboutWindow.Read(AboutWindow.Licenses[1]));
        Assert.Equal("0.9.0-beta", AboutWindow.Version);
    }

    [Fact]
    public void Devices_set_up_under_the_first_name_are_still_recognized()
    {
        byte[] prefs = NewDevice.CreatePrefs(1, 2);
        Assert.Equal("iPhone Transfer", Encoding.ASCII.GetString(prefs, 0x180, 15));
        Assert.True(NewDevice.IsOurs(prefs));
    }
}
