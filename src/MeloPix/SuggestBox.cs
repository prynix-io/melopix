using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace MeloPix;

/// <summary>
/// A text field with a list to choose from. Unlike an editable ComboBox it never changes its text by itself, for example
/// when the mouse wheel turns over it or when the list changes; that would change the genre of every selected song.
/// </summary>
[TemplatePart(Name = "PART_Popup", Type = typeof(Popup))]
[TemplatePart(Name = "PART_List", Type = typeof(ListBox))]
[TemplatePart(Name = "PART_Arrow", Type = typeof(ButtonBase))]
public sealed class SuggestBox : TextBox
{
    public static readonly DependencyProperty ChoicesProperty =
        DependencyProperty.Register(nameof(Choices), typeof(Func<IReadOnlyList<GenreChoice>>), typeof(SuggestBox));

    private Popup? _popup;
    private ListBox? _list;
    private ButtonBase? _arrow;
    private Window? _window;
    private bool _choosing, _typed;

    /// <summary>Asked each time the list opens, so it is always up to date.</summary>
    public Func<IReadOnlyList<GenreChoice>>? Choices { get => (Func<IReadOnlyList<GenreChoice>>?)GetValue(ChoicesProperty); set => SetValue(ChoicesProperty, value); }

    public bool IsOpen => _popup?.IsOpen == true;

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _popup = GetTemplateChild("PART_Popup") as Popup;
        _list = GetTemplateChild("PART_List") as ListBox;
        if (_list is not null) _list.PreviewMouseLeftButtonUp += List_MouseUp;
        _arrow = GetTemplateChild("PART_Arrow") as ButtonBase;
        if (_arrow is not null) _arrow.Click += (_, _) => { Focus(); SelectAll(); if (IsOpen) Close(); else Open(""); };
    }

    private void Open(string filter)
    {
        if (_popup is null || _list is null || IsReadOnly || !IsEnabled) return;
        IReadOnlyList<GenreChoice> found = Genres.Matching(Choices?.Invoke() ?? [], filter);
        if (found.Count == 0 || filter != "" && found.Count == 1 && found[0].Name == filter) { Close(); return; }
        var view = new ListCollectionView(found.ToList());
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(GenreChoice.Group)));
        _list.ItemsSource = view;
        // Enter takes the marked one. While typing, that is only a genre that begins with the text.
        _list.SelectedItem = found.FirstOrDefault(c => c.Name == Text) ?? (filter == "" ? null : found.FirstOrDefault(c => Genres.StartsWith(c, filter)));
        if (!IsOpen)
        {
            _popup.IsOpen = true;
            _window = Window.GetWindow(this);
            if (_window is not null)
            {
                _window.PreviewMouseDown += Window_MouseDown;
                _window.LocationChanged += Window_Moved;
                _window.SizeChanged += Window_Moved;
                _window.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(Window_Scrolled));
            }
        }
        if (_list.SelectedItem is { } marked) _list.ScrollIntoView(marked);
    }

    private void Close()
    {
        if (_popup is not null) _popup.IsOpen = false;
        if (_window is null) return;
        _window.PreviewMouseDown -= Window_MouseDown;
        _window.LocationChanged -= Window_Moved;
        _window.SizeChanged -= Window_Moved;
        _window.RemoveHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(Window_Scrolled));
        _window = null;
    }

    private void Choose(GenreChoice choice)
    {
        Write(choice.Name);
        Close();
        // Typing again replaces it.
        SelectAll();
    }

    private void Write(string text)
    {
        _choosing = true;
        SetCurrentValue(TextProperty, text);
        _choosing = _typed = false;
        CaretIndex = Text.Length;
    }

    protected override void OnTextChanged(TextChangedEventArgs e)
    {
        base.OnTextChanged(e);
        // Another selection or an undo changes the text too, and must not open the list.
        if (_choosing || !IsKeyboardFocused || Keyboard.Modifiers == ModifierKeys.Control && !Keyboard.IsKeyDown(Key.V)) return;
        _typed = true;
        if (Text.Trim() == "") Close();
        else Open(Text.Trim());
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        bool alt = Keyboard.Modifiers == ModifierKeys.Alt;
        e.Handled = true;
        if (!IsOpen && (key == Key.F4 && !alt || key == Key.Down)) Open("");
        else if (IsOpen && (key is Key.Escape || key == Key.F4 && !alt || alt && key is Key.Up)) Close();
        else if (IsOpen && key is (Key.Down or Key.Up)) Move(key == Key.Down ? 1 : -1);
        else if (IsOpen && key == Key.Enter && _list?.SelectedItem is GenreChoice choice) Choose(choice);
        else e.Handled = false;
        base.OnPreviewKeyDown(e);
    }

    private void Move(int step)
    {
        if (_list is null) return;
        _list.SelectedIndex = Math.Clamp(_list.SelectedIndex + step, 0, _list.Items.Count - 1);
        _list.ScrollIntoView(_list.SelectedItem);
    }

    // Another genre replaces the old one, so entering the field selects it all. A second click places the cursor.
    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        SelectAll();
    }

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonDown(e);
        // Clicks in the open list pass through here too.
        if (IsKeyboardFocused || _arrow?.IsMouseOver == true || _list?.IsMouseOver == true) return;
        e.Handled = Focus();
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        Close();
        // "k-pop" and "K-Pop" are one genre to the phone, so take the spelling from the list.
        if (_typed && Genres.Spelled(Choices?.Invoke() ?? [], Text) is var spelled && spelled != Text) Write(spelled);
        _typed = false;
    }

    private void List_MouseUp(object sender, MouseButtonEventArgs e)
    {
        // ContainerFromElement would give the group around the row.
        var at = e.OriginalSource as DependencyObject;
        while (at is Visual and not ListBoxItem) at = VisualTreeHelper.GetParent(at);
        if (at is ListBoxItem { Content: GenreChoice choice }) Choose(choice);
    }

    private void Window_MouseDown(object sender, MouseButtonEventArgs e) { if (!IsMouseOver && _list?.IsMouseOver != true) Close(); }
    private void Window_Moved(object? sender, EventArgs e) => Close();
    private void Window_Scrolled(object sender, ScrollChangedEventArgs e)
    {
        if (e.VerticalChange != 0 && e.OriginalSource is ScrollViewer scroller && scroller.IsAncestorOf(this)) Close();
    }
}
