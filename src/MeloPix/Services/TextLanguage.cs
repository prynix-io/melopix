using System.Text;

namespace MeloPix.Services;

/// <summary>
/// A way to read names that old programs stored without saying in which alphabet. Such text looks alike in every
/// alphabet, so apart from clear Thai (see <see cref="ThaiText"/>) the user has to say which one it is.
/// Names stored as Unicode need none of this and work in any language.
/// </summary>
public sealed record TextLanguage(string Name, int CodePage)
{
    public static readonly TextLanguage AsStored = new("As stored", 0);
    public static readonly TextLanguage Thai = new("Thai", 874);
    public static readonly IReadOnlyList<TextLanguage> All =
    [
        AsStored, Thai, new("Japanese", 932), new("Korean", 949), new("Chinese (Simplified)", 936), new("Chinese (Traditional)", 950),
        new("Vietnamese", 1258), new("Russian", 1251), new("Greek", 1253), new("Turkish", 1254), new("Hebrew", 1255), new("Arabic", 1256),
        new("Baltic", 1257), new("Central European", 1250),
    ];

    public string Read(byte[] bytes)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(CodePage).GetString(bytes);
    }

    // The drop-down shows this.
    public override string ToString() => Name;
}
