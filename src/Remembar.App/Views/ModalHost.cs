using ArcticGizmo.Avalonia.Palette;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Remembar.App.Views;

/// <summary>
/// A page with room for one modal over it: a dimmed layer and a card holding a title, a body and buttons. Inside the
/// window rather than a separate dialog window, so it never takes focus from another app, renders headless, and goes
/// when the page does. Esc or a click on the dimmed layer closes it (see <see cref="Close"/>).
/// </summary>
internal sealed class ModalHost : Panel
{
    private readonly Border _layer;
    private readonly Border _card;
    private readonly TextBlock _title;
    private readonly ContentControl _body = new();
    private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
    private Action? _onClose;

    public ModalHost(Control page)
    {
        Children.Add(page);

        _title = new TextBlock { FontSize = 16, FontWeight = FontWeight.SemiBold, Foreground = Ui.Brush(ThemeTokens.TextTitle), Margin = new Thickness(0, 0, 0, 12) };
        _card = new Border
        {
            Background = Ui.Brush(ThemeTokens.SurfaceRaised),
            BorderBrush = Ui.Brush(ThemeTokens.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(22, 18, 22, 18),
            Width = 500,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(24, 70, 24, 24),
            BoxShadow = BoxShadows.Parse("0 8 28 0 #5A000000"),
            Child = new StackPanel { Children = { _title, _body, new Border { Height = 16 }, _buttons } },
        };
        _card.PointerPressed += (_, e) => e.Handled = true; // a click inside the card isn't a click on the layer
        var scrim = new Border { Background = Ui.Brush(ThemeTokens.Surface), Opacity = 0.72 };
        _layer = new Border
        {
            IsVisible = false,
            Child = new Panel { Children = { scrim, new ScrollViewer { Content = _card } } },
        };
        _layer.PointerPressed += (_, _) => Close();
        Children.Add(_layer);
    }

    public bool IsOpen => _layer.IsVisible;

    /// <summary>Shows <paramref name="body"/> under <paramref name="title"/> with <paramref name="buttons"/> along the
    /// foot (the last is the primary one). <paramref name="onClose"/> runs however it closes.</summary>
    public void Open(string title, Control body, IEnumerable<Control> buttons, Action? onClose = null)
    {
        _title.Text = title;
        _body.Content = body;
        _buttons.Children.Clear();
        foreach (Control b in buttons) _buttons.Children.Add(b);
        _onClose = onClose;
        _layer.IsVisible = true;
    }

    /// <summary>Closes it, if open. True when it was.</summary>
    public bool Close()
    {
        if (!_layer.IsVisible) return false;
        _layer.IsVisible = false;
        _body.Content = null;
        Action? done = _onClose;
        _onClose = null;
        done?.Invoke();
        return true;
    }
}
