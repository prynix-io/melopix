using System.IO;

namespace MeloPix;

/// <summary>Where the program keeps its log, settings and the names of photos.</summary>
public static class DataFolder
{
    /// <summary>The program was called iPhone Transfer at first. What it kept under that name moves along once.</summary>
    public static string Find(string parent)
    {
        string now = Path.Combine(parent, "MeloPix"), before = Path.Combine(parent, "IphoneTransfer");
        if (Directory.Exists(now) || !Directory.Exists(before)) return now;
        try
        {
            Directory.Move(before, now);
            return now;
        }
        // Still in use, for example by the old program. Its folder works as well.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return before; }
    }
}
