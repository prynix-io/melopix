using System.Windows;

namespace MeloPix;

/// <summary>The guide in a window of its own. The program can be used while it is open.</summary>
public partial class GuideWindow : Window
{
    private static GuideWindow? _open;

    public GuideWindow()
    {
        InitializeComponent();
        DataContext = new GuideViewModel();
    }

    public static void ShowBeside(Window? owner)
    {
        if (_open is { } open)
        {
            if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
            open.Activate();
            return;
        }
        var guide = _open = new GuideWindow { Owner = owner };
        guide.Closed += (_, _) => _open = null;
        guide.Height = Math.Min(guide.Height, SystemParameters.WorkArea.Height);
        // Over the list and not over the code, which is on the right.
        if (owner is { WindowState: WindowState.Normal })
        {
            guide.WindowStartupLocation = WindowStartupLocation.Manual;
            guide.Left = owner.Left + 24;
            guide.Top = Math.Max(SystemParameters.VirtualScreenTop, owner.Top + 40);
        }
        else guide.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        guide.Show();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
