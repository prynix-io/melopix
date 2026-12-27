using System.IO;
using System.Windows;
using MeloPix.Services;

namespace MeloPix;

public partial class App : Application
{
    private static readonly string Folder = DataFolder.Find(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
    private static readonly string LogPath = Path.Combine(Folder, "log.txt");
    private static readonly string PatternPath = Path.Combine(Folder, "title-pattern.txt");
    private static readonly Lock LogLock = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, error) =>
        {
            Log(error.Exception.ToString());
            error.Handled = true;
            string text = $"{error.Exception.Message}\n\nDetails are in {LogPath}";
            try { AppDialog.Tell(MainWindow, "Something unexpected went wrong", text, isError: true); }
            // The program's own dialog may be what is broken.
            catch (Exception ex)
            {
                Log(ex.ToString());
                MessageBox.Show(text, "MeloPix", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        };
        var model = new MainViewModel(new AppleIPhoneClient(Log), photos: new ApplePhotoClient(Log), dataFolder: Folder, log: Log) { Pattern = LoadPattern() };
        Exit += (_, _) => SavePattern(model.Pattern);
        new MainWindow(model).Show();
    }

    private static string LoadPattern()
    {
        try
        {
            if (File.Exists(PatternPath) && TitlePattern.ToEnglish(File.ReadAllText(PatternPath)) is var saved && TitlePattern.IsValid(saved)) return saved;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log(ex.Message); }
        return TitlePattern.TitleOnly;
    }

    private static void SavePattern(string pattern)
    {
        if (!TitlePattern.IsValid(pattern)) return;
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(PatternPath, pattern);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log(ex.Message); }
    }

    private static void Log(string text)
    {
        lock (LogLock)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
                if (File.Exists(LogPath) && new FileInfo(LogPath).Length > 1_000_000) File.Delete(LogPath);
                File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text}{Environment.NewLine}");
            }
            catch (IOException) { /* Losing a log line must not stop a transfer. */ }
        }
    }
}
