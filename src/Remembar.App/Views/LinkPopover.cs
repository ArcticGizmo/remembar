using ArcticGizmo.Avalonia.Palette;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Remembar.Markdown;

namespace Remembar.App.Views;

/// <summary>
/// The card that opens under a link in a note when it's clicked: its words and where it goes, to change, with buttons to
/// open it, show it in its folder, copy it or take the link off. Enter (or Save) changes it; Esc, Cancel or a click
/// elsewhere leaves it as it was. The <see cref="MarkdownEditor"/> hosts it in a popup in the window's overlay layer, so
/// it never takes the focus from another app and renders headless.
/// </summary>
internal sealed class LinkPopover : Border
{
    private readonly TextBox _text;
    private readonly TextBox _target;
    private readonly TextBlock _hint;
    private readonly Button _open;
    private readonly Button _reveal;
    private readonly Action<string, string> _save;

    /// <param name="link">The link clicked.</param>
    /// <param name="save">Saves the words and target as typed (an empty target takes the link off).</param>
    /// <param name="open">Opens a target (the one in the box, typed or not).</param>
    /// <param name="reveal">Shows a path in its folder.</param>
    /// <param name="copy">Copies a target.</param>
    /// <param name="cancel">Closes it, changing nothing.</param>
    public LinkPopover(MdLink link, Action<string, string> save, Action<string> open, Action<string> reveal, Action<string> copy, Action cancel)
    {
        _save = save;
        Width = 380;
        Padding = new Thickness(14, 12, 14, 10);
        CornerRadius = new CornerRadius(10);
        BorderThickness = new Thickness(1);
        BorderBrush = Ui.Brush(ThemeTokens.Border);
        Background = Ui.Brush(ThemeTokens.SurfaceRaised);
        BoxShadow = BoxShadows.Parse("0 6 22 0 #50000000");

        _text = Box(link.Text, "The words shown");
        _target = Box(link.Target, "https://… or C:\\…");
        _hint = Ui.Muted("", 11.5);
        _hint.TextWrapping = TextWrapping.Wrap;
        _hint.Margin = new Thickness(0, 4, 0, 0);
        _target.TextChanged += (_, _) => Paint();

        _open = Ui.IconButton(Icons.OpenWindow, "Open it (Ctrl+click on the link does too)", () => open(Target), 15);
        _reveal = Ui.IconButton(Icons.Folder, "Show it in its folder", () => reveal(Target), 15);
        Button copyButton = Ui.IconButton(Icons.Copy, "Copy the link", () => copy(Target), 15);
        // Only a [words](target) link can lose its link: a bare address is a link by being one.
        Button unlink = Ui.IconButton(Icons.LinkOff, "Remove the link, keeping the words", () => save(link.Text, ""), 15);
        unlink.IsVisible = link.Source.Form == MdLinkForm.Markdown;
        foreach (Button b in (Button[])[_open, _reveal, copyButton, unlink]) b.Classes.Add(Ui.FlatClass);

        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { _open, _reveal, copyButton, unlink } };
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { Ui.TextButton("Cancel", cancel), Ui.TextButton("Save", Save, accent: true) },
        };
        var foot = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(-6, 10, 0, 0), Children = { tools, actions } };
        Grid.SetColumn(actions, 1);

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto"),
            RowSpacing = 6,
            ColumnSpacing = 10,
        };
        void Place(Control c, int row, int column, int span = 1)
        {
            Grid.SetRow(c, row);
            Grid.SetColumn(c, column);
            Grid.SetColumnSpan(c, span);
            grid.Children.Add(c);
        }
        Place(Label("Text"), 0, 0);
        Place(_text, 0, 1);
        Place(Label("Link"), 1, 0);
        Place(_target, 1, 1);
        Place(_hint, 2, 1);
        Place(foot, 3, 0, 2);
        Child = grid;

        // Enter saves from either box. Esc reaches the window first, which asks the editor to close this; the handler
        // here covers a host that doesn't.
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; Save(); }
            else if (e.Key == Key.Escape) { e.Handled = true; cancel(); }
        };
        Paint();
    }

    private string Target => _target.Text ?? "";

    /// <summary>Puts the keyboard in the words, all selected; in the target when the words are the address.</summary>
    public void FocusFirst()
    {
        TextBox box = _text.Text == _target.Text ? _target : _text;
        box.Focus();
        box.SelectAll();
    }

    /// <summary>Headless render only: types into the boxes.</summary>
    internal void PoseTyped(string? text, string? target)
    {
        if (text is not null) _text.Text = text;
        if (target is not null) _target.Text = target;
    }

    private void Save() => _save(_text.Text ?? "", Target);

    // What the target is, said under it; Open and Show in folder only where they'd do something.
    private void Paint()
    {
        (LinkKind kind, string resolved) = LinkTargets.Resolve(Target);
        _open.IsEnabled = kind != LinkKind.None;
        _reveal.IsVisible = kind == LinkKind.Path;
        _hint.Foreground = Ui.Brush(kind == LinkKind.None && Target.Trim().Length > 0 ? ThemeTokens.Warning : ThemeTokens.TextMuted);
        _hint.Text = kind switch
        {
            LinkKind.Web => "A web page. Ctrl+click opens it; middle-click opens a new window.",
            LinkKind.Path when LinkTargets.ShouldReveal(resolved) => "A program or script: a click shows it in its folder, never runs it.",
            LinkKind.Path => "A file or folder. Ctrl+click opens it.",
            _ when Target.Trim().Length == 0 => "No link: saving leaves just the words.",
            _ => "Not a web address or a full path, so it won't open.",
        };
    }

    private static TextBox Box(string text, string placeholder) => new()
    {
        Text = text,
        PlaceholderText = placeholder,
        MinHeight = 30,
        Padding = new Thickness(8, 5),
        VerticalContentAlignment = VerticalAlignment.Center,
    };

    private static TextBlock Label(string text) => new()
    {
        Text = text,
        FontSize = 12.5,
        Foreground = Ui.Brush(ThemeTokens.TextMuted),
        VerticalAlignment = VerticalAlignment.Center,
    };
}
