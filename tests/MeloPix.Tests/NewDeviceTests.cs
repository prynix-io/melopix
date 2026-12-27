using System.Text;
using Claunia.PropertyList;
using MeloPix.Services;
using Microsoft.Data.Sqlite;

namespace MeloPix.Tests;

public class NewDeviceTests
{
    private const ulong Catalog = 0x1122334455667788, User = 0x99AABBCCDDEEFF01;

    [Fact]
    public void IdentityFileIsTheOneApplesProgramWrites()
    {
        byte[] prefs = NewDevice.CreatePrefs(Catalog, User);

        Assert.Equal(1232, prefs.Length);
        Assert.Equal(Convert.FromHexString("6672706401001900" + "01000001" + "8877665544332211" + "01FFEEDDCCBBAA99" + "00000000"), prefs[..0x20]);
        Assert.Equal(prefs[0x0c..0x14], prefs[0x60..0x68]);
        // The magic, the version and 26 settings, apart from the IDs and names.
        Assert.Equal(31, prefs.Where((b, at) => b != 0 && at is not (>= 0x0c and < 0x1c or >= 0x60 and < 0x68 or >= 0x180 and < 0x2c0)).Count());
        Assert.Equal((Catalog ^ User).ToString("X16"), PhoneLibrary.ReadLibraryId(prefs));
    }

    [Fact]
    public void IdentityListHoldsTheSameIdentity()
    {
        byte[] prefs = NewDevice.CreateNewPrefs();
        string text = Encoding.UTF8.GetString(NewDevice.CreatePrefsList(prefs));

        Assert.StartsWith("<?xml", text);
        var root = (NSDictionary)PropertyListParser.Parse(Encoding.UTF8.GetBytes(text));
        Assert.Equal(prefs, ((NSData)root["iPodPrefs"]).Bytes);
        Assert.Equal(20, root.Count);
    }

    [Fact]
    public void OnlyItsOwnIdentityFileIsContinued()
    {
        byte[] prefs = NewDevice.CreateNewPrefs();
        Assert.True(NewDevice.IsOurs(prefs));
        prefs[0x9c] = 1;
        Assert.False(NewDevice.IsOurs(prefs));
        Assert.False(NewDevice.IsOurs(new byte[1232]));
    }

    [Fact]
    public void FirstSessionAddsOnlyTheHiddenEmptyPlaylist()
    {
        var library = new PhoneLibrary
        {
            Anchor = 0, DatabaseId = 5001, PrimaryContainerId = 5002, LibraryId = "X", Songs = [], UsedIds = new HashSet<long>(),
            Albums = new Dictionary<(string, string), long>(), Artists = new Dictionary<string, long>(),
        };
        var root = (NSDictionary)PropertyListParser.Parse(NewDevice.FirstOperation(library, "Ann's iPad"));

        Assert.Equal(1, ((NSNumber)root["revision"]).ToLong());
        List<NSDictionary> operations = ((NSArray)root["operations"]).Cast<NSDictionary>().ToList();
        Assert.Equal(["update_db_info", "insert_playlist"], operations.Select(o => o["operation"].ToString()));
        Assert.Equal([5001, 5002], operations.Select(o => ((NSNumber)o["pid"]).ToLong()));
        var container = (NSDictionary)operations[1]["container"];
        Assert.True(((NSNumber)container["is_hidden"]).ToBool());
        Assert.Equal("Ann's iPad", container["name"].ToString());
        Assert.Empty((NSArray)operations[1]["item_to_container"]);
    }

    [Theory]
    [InlineData("", null)]
    [InlineData("INSERT INTO db_info VALUES (1)", "db_info")]
    [InlineData("INSERT INTO _MLDatabaseProperties VALUES ('MLSyncClientSyncAnchor', '1')", "sync anchor")]
    [InlineData("INSERT INTO item_store VALUES (0)", null)]
    [InlineData("INSERT INTO item_store VALUES (0), (77)", "item_store")]
    [InlineData("INSERT INTO container VALUES (-9)", "container")]
    public void AnySignOfAnEarlierSyncIsFound(string change, string? sign)
    {
        string path = Path.GetTempFileName();
        try
        {
            using (var db = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                db.Open();
                using SqliteCommand command = db.CreateCommand();
                command.CommandText = "CREATE TABLE db_info (db_pid); CREATE TABLE _MLDatabaseProperties (key, value); CREATE TABLE item_store (sync_id);"
                    + "CREATE TABLE album (sync_id); CREATE TABLE album_artist (sync_id); CREATE TABLE container (sync_id);" + change;
                command.ExecuteNonQuery();
            }
            Assert.Equal(sign, PhoneLibrary.SignOfSync(path));
        }
        finally { File.Delete(path); }
    }
}
