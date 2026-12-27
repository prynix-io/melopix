using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace MeloPix;

/// <summary>A column header: the name, the sort arrow, and a button that opens the column's filter.</summary>
public partial class TableHeader : UserControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(string), typeof(TableHeader), new PropertyMetadata(""));
    public static readonly DependencyProperty FilterProperty = DependencyProperty.Register(nameof(Filter), typeof(ColumnFilter), typeof(TableHeader));

    private long _closedAt;

    public TableHeader() => InitializeComponent();

    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public ColumnFilter? Filter { get => (ColumnFilter?)GetValue(FilterProperty); set => SetValue(FilterProperty, value); }

    /// <summary>Makes a table hide the rows its filter does not show.</summary>
    public static void Connect<T>(DataGrid grid, RowList<T> rows, ListFilter<T> filter) where T : IFilterRow
    {
        ICollectionView view = CollectionViewSource.GetDefaultView(rows);
        view.Filter = row => ((T)row).IsShown;
        filter.Changed += () =>
        {
            // The view cannot be refreshed while a cell is being typed in.
            grid.CommitEdit(DataGridEditingUnit.Row, true);
            view.Refresh();
        };
    }

    private void FilterButton_Click(object sender, RoutedEventArgs e)
    {
        // Pressing the button while the panel is open has just closed it; do not open it again.
        if (Environment.TickCount64 - _closedAt < 250) return;
        Filter?.LoadValues();
        FilterPopup.IsOpen = true;
    }

    private void FilterPopup_Opened(object? sender, EventArgs e)
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void FilterPopup_Closed(object? sender, EventArgs e) => _closedAt = Environment.TickCount64;

    private void Done_Click(object sender, RoutedEventArgs e) => Close();

    private void Close()
    {
        FilterPopup.IsOpen = false;
        FilterButton.Focus();
    }

    private void Panel_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape && !(e.Key == Key.Enter && e.OriginalSource is TextBox)) return;
        SearchBox.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        Close();
        e.Handled = true;
    }

    // The panel belongs to the table, so keys and clicks it does not use would reach the table: Delete would remove songs.
    private void Panel_KeyDown(object sender, KeyEventArgs e) =>
        e.Handled = e.Handled || e.Key is Key.Delete or Key.Enter or Key.Up or Key.Down or Key.Left or Key.Right or Key.Home or Key.End or Key.PageUp or Key.PageDown or Key.F2
            || e.SystemKey is Key.Up or Key.Down;

    private void Panel_Mouse(object sender, MouseButtonEventArgs e) => e.Handled = true;
}
