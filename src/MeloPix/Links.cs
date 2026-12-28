using System.Diagnostics;

namespace MeloPix;

public sealed record Link(string Name, string Address);

/// <summary>Every address the program can open. It opens them in the browser, and only after a click.</summary>
public static class Links
{
    // Fill these in when the pages exist. Without an address there is no button. Keep .github/FUNDING.yml the same.
    private const string? KoFi = "https://ko-fi.com/prynix";
    private const string? GitHubSponsors = null;

    public const string Project = "https://github.com/prynix-io/melopix";

    public static IReadOnlyList<Link> Support { get; } = Ready(("Ko-fi", KoFi), ("GitHub Sponsors", GitHubSponsors));
    public static bool HasSupport => Support.Count > 0;

    public static IReadOnlyList<Link> Help { get; } =
    [
        new("Project page", Project),
        new("Report a problem", Project + "/issues"),
        new("Check for updates", Project + "/releases"),
    ];

    internal static IReadOnlyList<Link> Ready(params (string Name, string? Address)[] links) =>
        [.. links.Where(l => !string.IsNullOrWhiteSpace(l.Address)).Select(l => new Link(l.Name, l.Address!))];

    public static void Open(Link link) => Process.Start(new ProcessStartInfo(link.Address) { UseShellExecute = true })?.Dispose();
}
