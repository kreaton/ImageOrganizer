using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ImageOrganizer.Core;

namespace ImageOrganizer.Wpf.Ui;

/// <summary>
/// A box for several values: type them, or tick them in the list that drops down. The text is what counts
/// (see <see cref="ChoiceList"/>); the ticks follow it, so a typed value that isn't in the list works too.
/// </summary>
public partial class MultiChoiceBox : UserControl
{
    private List<string> _values = [];

    /// <summary>The text at the last <see cref="Chosen"/>, or as the app set it.</summary>
    private string _known = "";

    public MultiChoiceBox() => InitializeComponent();

    /// <summary>Whether the values are names that can have spaces, separated by commas (see <see cref="ChoiceList.Names"/>).</summary>
    public bool Names { get; set; }

    /// <summary>
    /// The user chose something else: at once when ticking, and for typing on Enter or when leaving the box, since a
    /// half-typed name means nothing yet. Not raised when the app sets <see cref="Text"/>.
    /// </summary>
    public event EventHandler? Chosen;

    public string Text
    {
        get => Box.Text;
        set => Box.Text = _known = value;
    }

    /// <summary>What is chosen, written the same way however it was typed; null when nothing is, so every file fits.</summary>
    public string? Choices => Parsed is { Values.Count: > 0 } choices ? choices.ToString() : null;

    private ChoiceList Parsed => ChoiceList.Parse(Text, Names);

    /// <summary>The values to offer, in this order. What is chosen stays.</summary>
    public void SetChoices(IEnumerable<string> values)
    {
        var offered = values.ToList();
        if (offered.SequenceEqual(_values))
            return; // an open list keeps its place
        _values = offered;
        if (List.IsOpen)
            FillList();
    }

    private void Choose(ChoiceList choices)
    {
        Box.Text = choices.ToString();
        RaiseChosen();
    }

    private void RaiseChosen()
    {
        if (Box.Text == _known)
            return;
        _known = Box.Text;
        Chosen?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Before the KeyDown handlers of the pane, which searches on Enter.</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            RaiseChosen();
        base.OnKeyDown(e);
    }

    protected override void OnIsKeyboardFocusWithinChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnIsKeyboardFocusWithinChanged(e);
        if (!IsKeyboardFocusWithin)
            RaiseChosen();
    }

    private void FillList()
    {
        var focused = Boxes.Children.OfType<CheckBox>().FirstOrDefault(b => b.IsKeyboardFocused)?.Tag as string;
        Boxes.Children.Clear();
        foreach (var value in _values)
        {
            // In a TextBlock, because a string would lose its first _ as an access key.
            var box = new CheckBox { Content = new TextBlock { Text = value }, Tag = value };
            box.Click += (_, _) => Choose(Parsed.With(value, box.IsChecked == true));
            Boxes.Children.Add(box);
        }
        ShowTicks();
        // An open list that gets other values keeps its place, for the keyboard and when scrolled.
        if (focused is not null)
            (Boxes.Children.OfType<CheckBox>().FirstOrDefault(b => (string)b.Tag == focused) ?? ExceptBox).Focus();
    }

    private void ShowTicks()
    {
        var choices = Parsed;
        ExceptBox.IsChecked = choices.Except;
        foreach (var box in Boxes.Children.OfType<CheckBox>())
            box.IsChecked = choices.Contains((string)box.Tag);
    }

    private void OnExcept(object sender, RoutedEventArgs e) =>
        Choose(Parsed with { Except = ExceptBox.IsChecked == true });

    private void OnTextChanged(object sender, TextChangedEventArgs e)
    {
        if (List.IsOpen)
            ShowTicks();
    }

    private void OnOpen(object sender, RoutedEventArgs e) => List.IsOpen = true;

    private void OnListOpened(object? sender, EventArgs e)
    {
        OpenButton.IsHitTestVisible = false;
        FillList();
        ExceptBox.Focus();
    }

    private void OnListClosed(object? sender, EventArgs e)
    {
        OpenButton.IsHitTestVisible = true;
        if (Keyboard.FocusedElement is null || List.IsKeyboardFocusWithin)
            Box.Focus();
    }

    /// <summary>Down and F4 open the list, as in a drop-down.</summary>
    private void OnBoxKeyDown(object sender, KeyEventArgs e)
    {
        if ((e.Key == Key.System ? e.SystemKey : e.Key) is not (Key.Down or Key.F4) || (Keyboard.Modifiers == ModifierKeys.Alt && e.SystemKey == Key.F4))
            return;
        e.Handled = true;
        List.IsOpen = true;
    }

    /// <summary>Esc and F4 close the list, and Enter does too and then searches, since the box gets the key as well.</summary>
    private void OnListKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Escape or Key.F4 or Key.Enter))
            return;
        e.Handled = true;
        List.IsOpen = false;
        Box.Focus();
        if (e.Key == Key.Enter && PresentationSource.FromVisual(this) is { } source)
            RaiseEvent(new KeyEventArgs(e.KeyboardDevice, source, e.Timestamp, Key.Enter) { RoutedEvent = KeyDownEvent });
    }
}
