using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace MeloPix;

public partial class AboutWindow : Window
{
    public sealed record License(string Name, string Resource);

    /// <summary>The texts travel inside the .exe, because that is the only file many people get.</summary>
    public static IReadOnlyList<License> Licenses { get; } =
    [
        new("Notices for the work of others", "THIRD-PARTY-NOTICES.txt"),
        new("MeloPix: GNU GPL 3.0", "LICENSE"),
        new("TagLibSharp: GNU LGPL 2.1", "LGPL-2.1.txt"),
        new("SQLitePCLRaw: Apache 2.0", "Apache-2.0.txt"),
        new(".NET: parts by others", "dotnet-third-party-notices.txt"),
    ];

    public AboutWindow()
    {
        InitializeComponent();
        VersionText.Text = $"Version {Version}. Free and open source, by PRYNIX";
        // An icon file holds several sizes, and Image would take the first one, which is small.
        AppIcon.Source = BitmapDecoder.Create(new Uri("pack://application:,,,/MeloPix;component/app.ico"), BitmapCreateOptions.None, BitmapCacheOption.OnLoad)
            .Frames.MaxBy(f => f.PixelWidth);
        LicenseBox.ItemsSource = Licenses;
        LicenseBox.SelectedIndex = 0;
    }

    /// <summary>Without the part after +, which names the exact state of the source code.</summary>
    public static string Version =>
        typeof(AboutWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "";

    public static string Read(License license)
    {
        using Stream stream = typeof(AboutWindow).Assembly.GetManifestResourceStream(license.Resource)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private void License_Changed(object sender, SelectionChangedEventArgs e)
    {
        LicenseText.Text = Read((License)LicenseBox.SelectedItem);
        LicenseText.ScrollToHome();
    }

    private void Link_Click(object sender, RoutedEventArgs e) => Links.Open((Link)((FrameworkElement)sender).DataContext);
}
