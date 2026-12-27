using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace MeloPix;

/// <summary>The bar at the bottom of the window while a song plays.</summary>
public partial class PlayerBar : UserControl
{
    public PlayerBar() => InitializeComponent();

    // The song jumps when the user lets go, not at every point on the way.
    private void Seek_DragStarted(object sender, DragStartedEventArgs e) => (DataContext as Player)?.BeginSeek();
    private void Seek_DragCompleted(object sender, DragCompletedEventArgs e) => (DataContext as Player)?.EndSeek();
}
