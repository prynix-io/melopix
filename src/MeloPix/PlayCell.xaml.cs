using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace MeloPix;

/// <summary>The play button of a row, for both tables.</summary>
public partial class PlayCell : UserControl
{
    public PlayCell() => InitializeComponent();

    private void Cell_MouseDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (Window.GetWindow(this)?.DataContext is MainViewModel model && model.Player.ToggleCommand.CanExecute(DataContext)) model.Player.ToggleCommand.Execute(DataContext);
    }
}
