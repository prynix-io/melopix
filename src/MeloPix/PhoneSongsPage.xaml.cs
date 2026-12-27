using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace MeloPix;

/// <summary>Only what WPF cannot bind: the grid's selection, and which cells may be edited.</summary>
public partial class PhoneSongsPage : UserControl
{
    public PhoneSongsPage()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.NewValue is PhoneSongsViewModel model)
            {
                TableHeader.Connect(Grid, model.Songs, model.Filter);
                model.Confirm = text => AppDialog.Ask(Window.GetWindow(this), $"Save to {Device.Name}?", text, "Save", "\uE8EA");
                model.Tell = (heading, text) => AppDialog.Tell(Window.GetWindow(this), heading, text);
                model.ConfirmDelete = (heading, text) => AppDialog.Ask(Window.GetWindow(this), heading, text, "Delete", "\uE74D", losesWork: true);
            }
        };
    }

    private PhoneSongsViewModel Model => (PhoneSongsViewModel)DataContext;

    private void Grid_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        Model.SetSelection(Grid.SelectedItems.OfType<PhoneSongItem>());

    private void Grid_BeginningEdit(object sender, DataGridBeginningEditEventArgs e) =>
        e.Cancel = Model.IsSaving || e.Row.Item is PhoneSongItem { Stored.IsSynced: false } || e.Column == ArtistColumn && e.Row.Item is PhoneSongItem { CanChangeArtist: false };

    // The value is written after this event; then the panel beside the table has to show it too.
    private void Grid_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e) =>
        Dispatcher.BeginInvoke(Model.Editor.Refresh, DispatcherPriority.Background);

    private void Digits_PreviewTextInput(object sender, TextCompositionEventArgs e) => e.Handled = !e.Text.All(char.IsAsciiDigit);

    // Space ticks the current row. Delete asks before it deletes.
    private void Grid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox) return;
        if (e.Key == Key.Delete && Model.DeleteCommand.CanExecute(null))
        {
            e.Handled = true;
            Model.DeleteCommand.Execute(null);
        }
        else if (e.Key == Key.Space && e.OriginalSource is not System.Windows.Controls.Primitives.ButtonBase
            && Grid.CurrentItem is { } item && Grid.ItemContainerGenerator.ContainerFromItem(item) is DataGridRow row)
        {
            row.IsSelected = !row.IsSelected;
            e.Handled = true;
        }
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key != Key.F5 || !Model.RefreshCommand.CanExecute(null)) return;
        Model.RefreshCommand.Execute(null);
        e.Handled = true;
    }

    // A tick adds or drops its own row. The table by itself would drop every other row first.
    private void Tick_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) || sender is not FrameworkElement { DataContext: PhoneSongItem song }
            || Grid.ItemContainerGenerator.ContainerFromItem(song) is not DataGridRow row) return;
        Grid.CommitEdit(DataGridEditingUnit.Row, true);
        Grid.Focus();
        Grid.CurrentCell = new DataGridCellInfo(song, TickColumn);
        row.IsSelected = !row.IsSelected;
        e.Handled = true;
    }

    private void TickAll_Click(object sender, RoutedEventArgs e)
    {
        if (Model.IsAllSelected == true) Grid.UnselectAll();
        else Grid.SelectAll();
        // The click has flipped the box by itself; show what is really selected.
        ((CheckBox)sender).GetBindingExpression(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty)?.UpdateTarget();
    }
}
