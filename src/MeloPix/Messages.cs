using System.IO;
using MeloPix.Services;

namespace MeloPix;

/// <summary>Turns a problem into what happened and what to do about it.</summary>
public static class Messages
{
    public static string Describe(Exception error) => error switch
    {
        PhoneException phone => Describe(phone),
        NotEnoughSpaceException space => $"Not enough space on the {Device.Name}: {Size(space.Needed)} needed, {Size(space.Free)} free. Free up space or remove some songs, then try again",
        PcFullException space => $"Not enough space on this PC: {Size(space.Needed)} needed for the next photo, {Size(space.Free)} free. Free up space or choose another drive, then try again",
        TimeoutException => $"The {Device.Name} is not responding. Unlock it, reconnect the cable, then try again",
        InvalidDataException => "Not a usable MP3, or the file is damaged",
        FileNotFoundException or DirectoryNotFoundException => "The file is no longer on this PC. It may have been moved or deleted",
        UnauthorizedAccessException => "No permission to read this file",
        IOException => "The file can't be read. Another program may have it open",
        _ => $"Something unexpected went wrong: {error.Message}",
    };

    private static string Describe(PhoneException error) => error.Problem switch
    {
        PhoneProblem.NoDriver => $"Install iTunes from Apple's website once. The driver comes with it, and you don't need to open iTunes. The iPhone or iPad then shows up here by itself",
        PhoneProblem.NoPhone => "Connect an iPhone or iPad with a USB cable and unlock it",
        PhoneProblem.NotAnswering => "Unlock the screen. If nothing happens in a few seconds, unplug the cable and plug it in again",
        PhoneProblem.ManyPhones => "More than one device is connected. Leave only one plugged in",
        PhoneProblem.NotTrusted => $"The {Device.Name} doesn't trust this PC yet. Click \"Try again\", then tap \"Trust\" on the {Device.Name}",
        PhoneProblem.TrustPending => $"Tap \"Trust\" on the {Device.Name} and enter its passcode",
        PhoneProblem.Locked => $"The {Device.Name} is locked. Unlock it, then try again",
        PhoneProblem.OtherAppOpen => "Close iTunes or Apple Devices, then try again",
        PhoneProblem.SyncLibraryOn => $"The {Device.Name} doesn't accept songs from a PC. In its Music settings, turn off \"Sync Library\", then try again",
        PhoneProblem.NeverSynced => $"This {Device.Name} has never received songs from a PC. Click \"{Device.Current.SetUp}\" once to get it ready",
        PhoneProblem.NoMusicLibrary => $"The {Device.Name} has no music library yet. Open its Music app once, then try again",
        PhoneProblem.UnclearLibrary => $"Another program or computer synced this {Device.Name} before and left it in a state this version can't use. Nothing was changed",
        PhoneProblem.NoPhotoLibrary => $"The {Device.Name} has no photo library yet. Open its Photos app once, then try again",
        PhoneProblem.UnknownPhotoLibrary => $"This iOS version stores photos in a way this program doesn't recognise. Nothing was changed on the {Device.Name}",
        PhoneProblem.LeftoverSync => $"Another sync is unfinished on the {Device.Name}. Close iTunes and 3uTools, then reconnect the cable",
        PhoneProblem.SongsWithoutAudio => $"Some songs on the {Device.Name} have no audio file: {error.Detail}. Delete them under \"Songs on {Device.Name}\", then try again",
        PhoneProblem.Disconnected => $"Lost the connection to the {Device.Name}. Check the cable, unlock the screen, then try again",
        PhoneProblem.SharedArtist => $"Other songs share this artist, so the {Device.Name} would rename it on all of them",
        PhoneProblem.OtherSpelling => $"The {Device.Name} already has this name spelled \"{error.Detail}\". Use the same spelling, then try again",
        PhoneProblem.SongChanged => $"This song has changed on the {Device.Name} since it was shown. Check it in the table, then try again",
        PhoneProblem.OtherSongsChanged => $"Something else on the {Device.Name} changed too, such as \"{error.Detail}\". Don't change anything else yet",
        PhoneProblem.NotSynced => $"This song came with the Apple Account, so only the Music app on the {Device.Name} can change or delete it",
        PhoneProblem.UnknownIos => "This iOS version replied in a way this program doesn't recognise, so nothing was sent",
        _ => $"Couldn't communicate with the {Device.Name}. Unlock it, reconnect the cable, then try again ({error.Message})",
    };

    public static string Songs(int count) => Count(count, "song");

    public static string Count(int count, string thing) => $"{count} {thing}{(count == 1 ? "" : "s")}";

    public static string Size(long bytes) => bytes >= 1_000_000_000 ? $"{bytes / 1e9:0.0} GB" : $"{bytes / 1e6:0} MB";
}
