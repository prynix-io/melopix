using System.Windows;
using System.Windows.Media;

namespace MeloPix;

/// <summary>Questions and warnings in the look of the program, in place of the message box of Windows.</summary>
public partial class AppDialog : Window
{
    private AppDialog(Window? owner, string heading, string body, string action, string icon, string colour)
    {
        InitializeComponent();
        Title = HeadingText.Text = heading;
        BodyText.Text = body;
        ActionButton.Content = action;
        IconText.Text = icon;
        IconText.Foreground = (Brush)FindResource(colour);
        IconBox.Background = (Brush)FindResource(colour + "Soft");

        if (owner is { IsVisible: true, Content: FrameworkElement area } && owner.WindowState != WindowState.Minimized
            && PresentationSource.FromVisual(owner)?.CompositionTarget is { } screen)
        {
            Owner = owner;
            Point corner = screen.TransformFromDevice.Transform(area.PointToScreen(new Point()));
            (Left, Top, Width, Height) = (corner.X, corner.Y, area.ActualWidth, area.ActualHeight);
            if (owner.WindowState == WindowState.Maximized) Scrim.CornerRadius = new CornerRadius();
        }
        else
        {
            Scrim.Background = Brushes.Transparent;
            SizeToContent = SizeToContent.WidthAndHeight;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
    }

    /// <summary>Asks before something is done. True when the user chose <paramref name="action"/>.</summary>
    public static bool Ask(Window? owner, string heading, string body, string action, string icon, bool losesWork = false)
    {
        AppDialog dialog = new(owner, heading, body, action, icon, losesWork ? "Danger" : "Primary");
        // Enter must not start anything by accident.
        dialog.Loaded += (_, _) => dialog.CancelButton.Focus();
        return dialog.ShowDialog() == true;
    }

    public static void Tell(Window? owner, string heading, string body, bool isError = false)
    {
        AppDialog dialog = new(owner, heading, body, "OK", isError ? "\uE783" : "\uE7BA", isError ? "Danger" : "Warning");
        dialog.CancelButton.Visibility = Visibility.Collapsed;
        dialog.CancelButton.IsCancel = false;
        dialog.ActionButton.IsCancel = dialog.ActionButton.IsDefault = true;
        dialog.Loaded += (_, _) => dialog.ActionButton.Focus();
        dialog.ShowDialog();
    }

    private void Action_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
