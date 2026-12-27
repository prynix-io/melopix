using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;

namespace MeloPix;

/// <summary>Only what WPF cannot bind: the folder dialog, and how many photos fit in a row.</summary>
public partial class PhotosPage : UserControl
{
    private const double TileWidth = 138;

    public PhotosPage()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.NewValue is not PhotosViewModel model) return;
            FitColumns();
            model.ChooseFolder = () =>
            {
                var dialog = new OpenFolderDialog { Title = "Choose where to copy the photos", DefaultDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures) };
                // The same folder again, because what is there already isn't copied twice.
                if (Directory.Exists(model.LastFolder)) dialog.InitialDirectory = model.LastFolder;
                return dialog.ShowDialog(Window.GetWindow(this)) == true ? dialog.FolderName : null;
            };
            model.OpenFolder = folder =>
            {
                if (Directory.Exists(folder)) Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true })?.Dispose();
            };
        };
    }

    private PhotosViewModel Model => (PhotosViewModel)DataContext;

    private void Photos_SizeChanged(object sender, SizeChangedEventArgs e) => FitColumns();

    // The first layout can come before the data. 18 is the room for the scroll bar.
    private void FitColumns()
    {
        if (DataContext is PhotosViewModel model && PhotoList.ActualWidth > 0) model.Columns = (int)((PhotoList.ActualWidth - 18) / TileWidth);
    }

    private void Groups_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Model.Selected is not { } group) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (Model.Selected != group || PhotoList.Items.Count == 0) return;
            // Coming from below, the heading ends up at the top.
            PhotoList.ScrollIntoView(PhotoList.Items[^1]);
            PhotoList.UpdateLayout();
            PhotoList.ScrollIntoView(group);
        });
    }

    // Space ticks the group that has the focus.
    private void Groups_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space || e.OriginalSource is not ListBoxItem { DataContext: PhotoGroup group }) return;
        if (group.ToggleCommand.CanExecute(null)) group.ToggleCommand.Execute(null);
        e.Handled = true;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key != Key.F5 || !Model.RefreshCommand.CanExecute(null)) return;
        Model.RefreshCommand.Execute(null);
        e.Handled = true;
    }
}
