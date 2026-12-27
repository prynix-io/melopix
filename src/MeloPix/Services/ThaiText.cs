using System.Text;

namespace MeloPix.Services;

/// <summary>Repairs Thai text that was stored as TIS-620/Windows-874 or UTF-8 but read as Western text.</summary>
public static class ThaiText
{
    private static readonly Encoding Western;
    private static readonly Encoding Thai;
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);

    static ThaiText()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Western = Encoding.GetEncoding(1252, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        Thai = Encoding.GetEncoding(874);
    }

    /// <summary>The repaired text, or null when the text does not look like garbled Thai.</summary>
    public static string? Repair(string? text) => Repair([text ?? ""])[0];

    /// <summary>
    /// The song with its garbled Thai names repaired, or null when there are none. Some names could be Thai or, for
    /// example, Chinese. They count as Thai only when <paramref name="amongThai"/> says that the songs around them are.
    /// </summary>
    public static SongInfo? Repair(SongInfo song, bool amongThai = false)
    {
        string?[] names = Repair([song.Title, song.Artist, song.Album, song.AlbumArtist, song.Genre], amongThai);
        return names.All(n => n is null) ? null : song with
        {
            Title = names[0] ?? song.Title, Artist = names[1] ?? song.Artist, Album = names[2] ?? song.Album,
            AlbumArtist = names[3] ?? song.AlbumArtist, Genre = names[4] ?? song.Genre,
        };
    }

    // The names of one song are judged together: a short name alone could be Thai or Korean, all of them rarely can.
    private static string?[] Repair(string[] names, bool amongThai = false)
    {
        string?[] repaired = names.Select(FromUtf8).ToArray();
        byte[][] stored = names.Select((n, i) => repaired[i] is null && n.Any(c => c >= 0x80) ? ToBytes(n) ?? [] : []).ToArray();
        // A lone accented letter (Beyoncé, Motörhead) is Western. Thai words give runs of such letters.
        List<byte[]> evidence = stored.Where(b => LongestRun(b) >= 3).ToList();
        if (evidence.Count == 0 || !IsThai(evidence, amongThai)) return repaired;
        for (int i = 0; i < names.Length; i++)
            if (LongestRun(stored[i]) >= 2 && IsWellFormed(stored[i])) repaired[i] = Thai.GetString(stored[i]);
        return repaired;
    }

    /// <summary>True for a name in an unknown alphabet. Names in Latin letters do not have four accented ones in a row.</summary>
    public static bool IsUnreadable(string name) => name.Any(c => c >= 0x80) && ToBytes(name) is { } bytes && LongestRun(bytes) >= 4;

    private static int LongestRun(byte[] bytes)
    {
        int run = 0, longest = 0;
        foreach (byte b in bytes) longest = Math.Max(longest, run = b < 0x80 ? 0 : run + 1);
        return longest;
    }

    /// <summary>
    /// How rare each letter from 0xA1 to 0xFB is in Thai song names, as -10 ln(share). Old Russian, Greek, Arabic, Korean
    /// and Chinese names use the same bytes, but they come out as rare Thai letters or in an order Thai does not have.
    /// </summary>
    private static readonly byte[] Rarity =
    [
        30, 50, 93, 40, 93, 83, 35, 40, 54, 47, 60, 93, 58, 83, 70, 68, 88, 72, 57, 37, 42, 60, 41, 44, 29, 40, 45, 61, 69, 43, 52,
        58, 33, 35, 29, 70, 37, 93, 36, 56, 61, 40, 38, 88, 30, 74, 81, 44, 30, 29, 53, 37, 38, 60, 47, 45, 46, 93, 99, 99, 99, 99,
        93, 31, 43, 51, 43, 40, 93, 71, 51, 32, 34, 61, 67, 44, 93, 93, 93, 93, 93, 93, 93, 93, 93, 93, 93, 93, 93, 93, 93,
    ];

    private static bool IsThai(List<byte[]> names, bool amongThai)
    {
        if (!names.All(IsWellFormed)) return false;
        List<byte> letters = names.SelectMany(n => n).Where(b => b >= 0xA1).ToList();
        if (letters.Count == 0 || letters.Any(b => b > 0xFB) || letters.Average(b => Rarity[b - 0xA1]) > 45) return false;
        int marks = letters.Count(b => b is >= 0xD0 and <= 0xD9 or >= 0xE0 and <= 0xEC);
        return amongThai || marks * 10 >= letters.Count
            // Russian and Greek capitals all lie in this part of the table.
            && letters.Any(b => b is not (>= 0xC0 and <= 0xDF))
            && !names.All(IsInChinesePairs);
    }

    /// <summary>True when the bytes also form common Chinese characters or Korean syllables, which take two bytes each.</summary>
    private static bool IsInChinesePairs(byte[] name)
    {
        for (int i = 0; i < name.Length; i++)
        {
            if (name[i] < 0x80) continue;
            if (name[i] is not (>= 0xB0 and <= 0xD7) || ++i == name.Length || name[i] < 0xA1) return false;
        }
        return true;
    }

    /// <summary>True when every vowel and tone mark has the consonant it belongs to.</summary>
    private static bool IsWellFormed(byte[] name)
    {
        for (int i = 0; i < name.Length; i++)
        {
            byte before = i > 0 ? name[i - 1] : (byte)0;
            bool fits = name[i] switch
            {
                < 0x80 or 0x85 or >= 0x91 and <= 0x97 or 0xA0 => true,
                0xA3 or 0xA5 or 0xDF or 0xEF or 0xFA or 0xFB => false, // obsolete letters and signs
                // Vowels above and below
                0xD1 or >= 0xD4 and <= 0xDA or 0xE7 or 0xED => IsConsonant(before) || name[i] == 0xED && IsTone(before),
                >= 0xE8 and <= 0xEC or 0xEE => IsConsonant(before) || IsVowelMark(before),
                // Vowels after
                0xD0 or 0xD2 or 0xD3 or 0xE5 => IsConsonant(before) || IsTone(before) || IsVowelMark(before) || name[i] == 0xD0 && before == 0xD2,
                // Vowels before. Old tags are cut off after 30 letters, and some people type two of 0xE0 for 0xE1.
                >= 0xE0 and <= 0xE4 => i == name.Length - 1 || IsConsonant(name[i + 1]) || name[i] == 0xE0 && name[i + 1] == 0xE0,
                >= 0xA1 and <= 0xFB and not (>= 0xDB and <= 0xDE) => true,
                _ => false,
            };
            if (!fits) return false;
        }
        return true;

        static bool IsConsonant(byte b) => b is >= 0xA1 and <= 0xCE;
        static bool IsVowelMark(byte b) => b is 0xD1 or >= 0xD4 and <= 0xDA or 0xE7 or 0xED;
        static bool IsTone(byte b) => b is >= 0xE8 and <= 0xEC or 0xEE;
    }

    /// <summary>
    /// Text in any language that was stored as UTF-8 but read as Western text, or null when it is something else.
    /// Western text practically never happens to be valid UTF-8, so this needs no confirmation. Only a short Thai word
    /// such as แนน can be both.
    /// </summary>
    public static string? FromUtf8(string text)
    {
        if (!text.Any(c => c >= 0x80) || ToBytes(text) is not { } bytes) return null;
        try { return StrictUtf8.GetString(bytes) is var utf8 && !utf8.Any(char.IsControl) && !(HasOnlyLoneLetters(utf8) && IsWellFormed(bytes)) ? utf8 : null; }
        catch (DecoderFallbackException) { return null; }
    }

    /// <summary>True when each letter outside ASCII takes three bytes from 0xE0 or 0xE1 on and is a whole word.</summary>
    private static bool HasOnlyLoneLetters(string text)
    {
        for (int i = 0; i < text.Length; i++)
            if (text[i] >= 0x80 && (text[i] is not (>= '\u0800' and <= '\u1FFF') || i > 0 && char.IsLetter(text[i - 1]) || i + 1 < text.Length && char.IsLetter(text[i + 1])))
                return false;
        return true;
    }

    /// <summary>Control characters that are really curly quotes, dashes and the like in Windows-1252.</summary>
    public static string WesternSigns(string text) => string.Concat(text.Select(c =>
    {
        if (c is < '\u0080' or > '\u009F') return c;
        try { return Western.GetString([(byte)c])[0]; }
        catch (DecoderFallbackException) { return ' '; }
    }));

    /// <summary>The bytes behind Western text, or null when the text holds other characters and so was read correctly.</summary>
    public static byte[]? ToBytes(string text)
    {
        var bytes = new byte[text.Length];
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] <= 0xFF) { bytes[i] = (byte)text[i]; continue; }
            // Curly quotes, the euro sign and similar occupy 0x80-0x9F in Windows-1252.
            try { bytes[i] = Western.GetBytes([text[i]])[0]; }
            catch (EncoderFallbackException) { return null; }
        }
        return bytes;
    }
}
