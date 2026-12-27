using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace MeloPix;

/// <summary>Only what WPF cannot bind: drag and drop, file dialogs and the grid's selection.</summary>
public partial class MainWindow : Window
{
    private const string RowsFormat = "MeloPix.Songs";

    private readonly MainViewModel _model;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };
    private Point _dragStart;
    private SongItem? _dropRow;
    private bool _selecting;

    public MainWindow(MainViewModel model)
    {
        InitializeComponent();
        DataContext = _model = model;
        TableHeader.Connect(SongGrid, model.Songs, model.Filter);
        model.Confirm = text => AppDialog.Ask(this, "Clear the whole list?", text, "Clear all", "\uE74D", losesWork: true);
        model.ConfirmSetUp = () => AppDialog.Ask(this, $"Set up this {Device.Name}?",
            $"This gets the {Device.Name} ready to receive songs from this program. It takes a few seconds, and the music already on it stays.\n\n"
            + $"After that, don't sync this {Device.Name} with iTunes or Apple Devices. They can remove the songs you send from here. This setup can't be undone in this program.",
            Device.Current.SetUp, "\uE8EA");
        model.SelectionWanted += Select;
        Closed += (_, _) => model.Player.Dispose();
        _timer.Tick += async (_, _) => await model.RefreshPhoneAsync();
        Loaded += async (_, _) =>
        {
            _timer.Start();
            await model.RefreshPhoneAsync();
        };
    }

    // Windows 11 can paint the title bar in the header's colour. Older versions ignore the request.
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        IntPtr window = new WindowInteropHelper(this).Handle;
        Color header = ((SolidColorBrush)FindResource("Header")).Color;
        int caption = header.R | header.G << 8 | header.B << 16, text = 0xFFFFFF;
        DwmSetWindowAttribute(window, 35, ref caption, sizeof(int));
        DwmSetWindowAttribute(window, 36, ref text, sizeof(int));
    }

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_model.IsSending)
        {
            e.Cancel = true;
            string heading = "Songs are still being sent", risk = $"Closing now could leave a song half-copied on the {Device.Name}. ";
            if (!_model.StopCommand.CanExecute(null)) AppDialog.Tell(this, heading, risk + "Sending is about to stop. Close the program then.");
            else if (AppDialog.Ask(this, heading, risk + "Stop sending first, or wait until it is done.", "Stop sending", "\uE7BA")) _model.Stop();
        }
        else if (_model.Photos.IsCopying)
        {
            e.Cancel = true;
            if (AppDialog.Ask(this, "Photos are still being copied", "Stop copying first, or wait until it is done. What is already copied stays, and copying again later continues where it stopped.", "Stop copying", "\uE7BA"))
                _model.Photos.Stop();
        }
        else if (_model.SendPhotos.IsSending)
        {
            e.Cancel = !AppDialog.Ask(this, $"The {Device.Name} is still getting photos", $"Closing ends this. What is already saved on the {Device.Name} stays there.", "Stop and close", "\uE7BA");
            if (!e.Cancel) _model.SendPhotos.Stop();
        }
        else if (_model.IsBusy)
        {
            e.Cancel = true;
            AppDialog.Tell(this, $"The {Device.Name} is still being changed", "Wait until it is done, then close. If a stop button is shown next to the progress bar, it ends sooner.");
        }
        else
        {
            var lost = new List<string>();
            if (_model.HasUnsentChanges) lost.Add($"Your changes to the songs in the list have not been sent to the {Device.Name}.");
            if (_model.PhoneSongs.UnsavedCount is > 0 and int count) lost.Add($"Your edits to {Messages.Songs(count)} under \"Songs on {Device.Name}\" have not been saved.");
            e.Cancel = lost.Count > 0 && !AppDialog.Ask(this, "Close and lose your changes?", string.Join("\n\n", lost), "Close anyway", "\uE7BA", losesWork: true);
        }
        base.OnClosing(e);
    }

    private void About_Click(object sender, RoutedEventArgs e) => new AboutWindow { Owner = this }.ShowDialog();

    // Apple's own address for the newest 64-bit iTunes, which installs the driver.
    private void GetDriver_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("https://www.apple.com/itunes/download/win64") { UseShellExecute = true })?.Dispose();

    // ---- Undo ----

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        bool undo = e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control;
        bool redo = e.Key == Key.Y && Keyboard.Modifiers == ModifierKeys.Control || e.Key == Key.Z && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift);
        // Text boxes undo their own typing. Those in the panel write to the songs at once, so there the list does it.
        if (!undo && !redo || !_model.IsAddPage || Keyboard.FocusedElement is TextBox && !EditorPanel.IsKeyboardFocusWithin) return;
        ICommand command = undo ? _model.UndoCommand : _model.RedoCommand;
        if (command.CanExecute(null)) command.Execute(null);
        e.Handled = true;
    }

    // ---- Adding files ----

    private async void AddFiles_Click(object sender, RoutedEventArgs e)
    {
        if (!_model.IsAddPage) return;
        var dialog = new OpenFileDialog { Filter = "MP3 files|*.mp3", Multiselect = true, Title = "Choose songs" };
        if (_model.CanChangeList && dialog.ShowDialog(this) == true) await _model.AddAsync(dialog.FileNames);
    }

    private async void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Multiselect = true, Title = "Choose music folders" };
        if (dialog.ShowDialog(this) == true) await _model.AddAsync(dialog.FolderNames);
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (e.Data.GetDataPresent(RowsFormat))
        {
            e.Effects = DragDropEffects.Move;
            MarkDropRow(RowAt(e));
            return;
        }
        if (_model.IsPhotosPage || _model.IsAddPhotosPage)
        {
            e.Effects = _model.SendPhotos.CanChange && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            return;
        }
        bool files = _model.CanChangeList && e.Data.GetDataPresent(DataFormats.FileDrop);
        e.Effects = files ? DragDropEffects.Copy : DragDropEffects.None;
        _model.IsDragging = files;
    }

    private void Window_DragLeave(object sender, DragEventArgs e)
    {
        // Also raised when moving between controls; the next DragOver turns it back on.
        _model.IsDragging = false;
        MarkDropRow(null);
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        _model.IsDragging = false;
        MarkDropRow(null);
        if (e.Data.GetData(RowsFormat) is SongItem[] songs)
        {
            _model.MoveTo(songs, RowAt(e) is { } row ? _model.Songs.IndexOf(row) : _model.Songs.Count);
            return;
        }
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
        {
            Activate();
            if (_model.IsPhotosPage || _model.IsAddPhotosPage)
            {
                _model.IsAddPhotosPage = true;
                await _model.SendPhotos.AddAsync(paths);
            }
            else await _model.AddAsync(paths);
        }
    }

    // ---- Dragging rows ----

    private void Handle_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(this);
        // Without this, pressing on one of several selected rows would drop the others from the selection.
        if (sender is FrameworkElement { DataContext: SongItem song } && _model.Selected.Count > 1 && _model.Selected.Contains(song)
            && Keyboard.Modifiers == ModifierKeys.None)
            e.Handled = true;
    }

    private void Handle_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || !_model.CanChangeList || sender is not FrameworkElement { DataContext: SongItem song } handle) return;
        if (Math.Abs(e.GetPosition(this).Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        SongItem[] songs = _model.Selected.Contains(song) ? [.. _model.Selected] : [song];
        DragDrop.DoDragDrop(handle, new DataObject(RowsFormat, songs), DragDropEffects.Move);
        MarkDropRow(null);
    }

    private SongItem? RowAt(DragEventArgs e)
    {
        DependencyObject? hit = SongGrid.InputHitTest(e.GetPosition(SongGrid)) as DependencyObject;
        while (hit is not null and not DataGridRow) hit = VisualTreeHelper.GetParent(hit);
        if (hit is not DataGridRow { Item: SongItem song } row) return null;
        // The lower half of a row means "after it", which is before the next one.
        if (e.GetPosition(row).Y <= row.ActualHeight / 2) return song;
        return _model.Songs.Skip(_model.Songs.IndexOf(song) + 1).FirstOrDefault(s => s.IsShown);
    }

    private void MarkDropRow(SongItem? row)
    {
        if (_dropRow == row) return;
        if (_dropRow is not null) _dropRow.IsDropTarget = false;
        _dropRow = row;
        if (row is not null) row.IsDropTarget = true;
    }

    // ---- Table ----

    private void SongGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_selecting) _model.SetSelection(SongGrid.SelectedItems.OfType<SongItem>());
    }

    private void Select(IReadOnlyList<SongItem> songs)
    {
        // The rows were just rearranged, so a sort arrow would no longer be true.
        foreach (DataGridColumn column in SongGrid.Columns) column.SortDirection = null;
        // One report at the end instead of one per row.
        _selecting = true;
        SongGrid.SelectedItems.Clear();
        if (songs.Count == SongGrid.Items.Count) SongGrid.SelectAll();
        else foreach (SongItem song in songs) SongGrid.SelectedItems.Add(song);
        _selecting = false;
        _model.SetSelection(songs);
        if (songs.Count == 0) return;
        if (!EditorPanel.IsKeyboardFocusWithin) EditorPanel.ScrollToTop();
        SongGrid.ScrollIntoView(songs[0]);
        SongGrid.CurrentCell = new DataGridCellInfo(songs[0], TitleColumn);
    }

    private void SongGrid_Sorting(object sender, DataGridSortingEventArgs e)
    {
        // Sort the list itself, because its order is the play order.
        e.Handled = true;
        if (!_model.CanChangeList) return;
        bool descending = e.Column.SortDirection == ListSortDirection.Ascending;
        _model.SortBy(e.Column.SortMemberPath, descending);
        e.Column.SortDirection = descending ? ListSortDirection.Descending : ListSortDirection.Ascending;
    }

    private void SongGrid_BeginningEdit(object sender, DataGridBeginningEditEventArgs e) =>
        e.Cancel = !_model.CanChangeList || e.Row.Item is SongItem { CanEdit: false };

    private void SongGrid_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e) =>
        // The value is written after this event.
        Dispatcher.BeginInvoke(_model.NumberWhereNeeded, DispatcherPriority.Background);

    private void Editor_LostFocus(object sender, KeyboardFocusChangedEventArgs e) => _model.NumberWhereNeeded();

    private void Digits_PreviewTextInput(object sender, TextCompositionEventArgs e) => e.Handled = !e.Text.All(char.IsAsciiDigit);
}
