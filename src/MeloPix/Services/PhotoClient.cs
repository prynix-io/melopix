using System.IO;
using System.Security.Cryptography;

namespace MeloPix.Services;

/// <summary>Photos on the connected phone. Nothing here changes the phone.</summary>
public interface IPhotoClient
{
    IReadOnlyList<PhonePhoto> ReadPhotos(Action<double> progress, CancellationToken stop);
    /// <summary>Gives the small picture the phone keeps of each photo, as a JPEG, or null where it has none.</summary>
    void ReadThumbnails(IReadOnlyList<PhonePhoto> photos, Action<PhonePhoto, byte[]?> got);
    CopyOutcome CopyPhotos(IReadOnlyList<PhonePhoto> photos, string folder, bool keepOriginals, Action<int, long> progress, CancellationToken stop);
    /// <summary>The fingerprint of each photo's file, or null where the file is not on the phone.</summary>
    IReadOnlyList<byte[]?> HashPhotos(IReadOnlyList<PhonePhoto> photos, CancellationToken stop);
}

public sealed class ApplePhotoClient(Action<string> log) : IPhotoClient
{
    private const int LargestThumbnail = 5_000_000;

    public IReadOnlyList<PhonePhoto> ReadPhotos(Action<double> progress, CancellationToken stop)
    {
        using AppleDevice device = AppleDevice.Open();
        using PhoneFiles files = device.OpenFiles();
        try
        {
            IReadOnlyList<PhonePhoto> photos = PhotoLibrary.Read(files, stop, progress);
            log($"read a list of {photos.Count} photos");
            return photos;
        }
        catch (PhoneException ex)
        {
            log($"reading the photos failed: {ex.Message}");
            throw;
        }
    }

    public void ReadThumbnails(IReadOnlyList<PhonePhoto> photos, Action<PhonePhoto, byte[]?> got)
    {
        using AppleDevice device = AppleDevice.Open();
        using PhoneFiles files = device.OpenFiles();
        foreach (PhonePhoto photo in photos)
        {
            string path = $"/PhotoData/Thumbnails/V2{photo.PhonePath}/5005.JPG";
            got(photo, files.FindSize(path) is > 0 and < LargestThumbnail ? files.ReadAll(path) : null);
        }
    }

    public IReadOnlyList<byte[]?> HashPhotos(IReadOnlyList<PhonePhoto> photos, CancellationToken stop)
    {
        using AppleDevice device = AppleDevice.Open();
        using PhoneFiles files = device.OpenFiles();
        return photos.Select(photo =>
        {
            if (files.FindSize(photo.PhonePath) is null) return null;
            using var hash = SHA256.Create();
            using (var into = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write)) files.Read(photo.PhonePath, into, stop);
            return hash.Hash;
        }).ToList();
    }

    public CopyOutcome CopyPhotos(IReadOnlyList<PhonePhoto> photos, string folder, bool keepOriginals, Action<int, long> progress, CancellationToken stop)
    {
        // Thousands of photos take longer than a PC waits before it goes to sleep.
        KeepAwake.On();
        try
        {
            using AppleDevice device = AppleDevice.Open();
            using PhoneFiles files = device.OpenFiles();
            CopyOutcome done = new PhotoCopier(files, keepOriginals).Copy(photos, folder, progress, stop);
            log($"copied {done.Copied} of {photos.Count} photos, skipped {done.Skipped}, missing {done.Missing.Count}{(done.Error is null ? "" : $", stopped by {done.Error}")}");
            return done;
        }
        finally { KeepAwake.Off(); }
    }
}
