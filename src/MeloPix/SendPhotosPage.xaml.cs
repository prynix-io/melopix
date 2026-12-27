using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace MeloPix;

/// <summary>Only what WPF cannot bind: the file dialogs.</summary>
public partial class SendPhotosPage : UserControl
{
    public SendPhotosPage() => InitializeComponent();

    private SendPhotosViewModel Model => (SendPhotosViewModel)DataContext;

    private async void AddFiles_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose photos and videos", Multiselect = true,
            Filter = "Photos and videos|*.jpg;*.jpeg;*.heic;*.heif;*.png;*.gif;*.webp;*.tif;*.tiff;*.dng;*.mov;*.mp4;*.m4v",
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) await Model.AddAsync(dialog.FileNames);
    }

    private void Guide_Click(object sender, RoutedEventArgs e) => GuideWindow.ShowBeside(Window.GetWindow(this));

    private async void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Multiselect = true, Title = "Choose photo folders" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) await Model.AddAsync(dialog.FolderNames);
    }
}
