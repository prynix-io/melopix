using System.IO;
using System.Text.RegularExpressions;

namespace MeloPix.Services;

/// <summary>Names of copied photos on the PC. They keep the names from the phone, so a photo sent back is recognised.</summary>
public static partial class PhotoNames
{
    /// <summary>The synced album's name, or the month the photo was taken in, such as "202612__".</summary>
    public static string Folder(PhonePhoto photo) =>
        photo.Album.Trim() != "" ? Safe(photo.Album) : photo.Taken.ToString("yyyyMM", System.Globalization.CultureInfo.InvariantCulture) + "__";

    /// <summary>The name without its ending.</summary>
    public static string Stem(PhonePhoto photo) => Safe(Path.GetFileNameWithoutExtension(photo.Name.Replace('/', '_').Replace('\\', '_')));

    /// <summary>iTunes can turn a HEIC into a JPEG and keep the old name. The ending has to fit what is in the file.</summary>
    public static string Extension(PhonePhoto photo)
    {
        string shown = Path.GetExtension(photo.Name), real = Path.GetExtension(photo.PhonePath);
        static string Kind(string ending) => ending.ToLowerInvariant() is ".jpeg" ? ".jpg" : ending.ToLowerInvariant();
        return Kind(shown) == Kind(real) ? shown : real;
    }

    public static string Numbered(string stem, int number) => number == 1 ? stem : $"{stem} ({number})";

    /// <summary>A name from the phone as Windows accepts it, and never one that leads to another folder.</summary>
    internal static string Safe(string name)
    {
        string safe = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim().TrimEnd('.', ' ');
        if (safe == "") return "_";
        if (safe.Length > 120) safe = safe[..(char.IsHighSurrogate(safe[119]) ? 119 : 120)].TrimEnd('.', ' ');
        return Reserved().IsMatch(safe) ? "_" + safe : safe;
    }

    [GeneratedRegex(@"^(CON|PRN|AUX|NUL|COM\d|LPT\d)(\.|$)", RegexOptions.IgnoreCase)] private static partial Regex Reserved();
}
