using System.Globalization;
using ArcticGizmo.Avalonia.Palette;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Remembar.Parsing;
using Remembar.Reminders;
using Remembar.Todos;

namespace Remembar.App.Views;

/// <summary>
/// The start-up summary as a small card beside the strip: the headline ("2 overdue · 1 due today"), then the most
/// pressing items with their due labels. It stays until dismissed (the ×); clicking the rest opens the palette. Like
/// the strip, it never takes focus and shows on every virtual desktop.
/// </summary>
internal sealed class DigestCard : Window
{
    public const double WidthDip = 300;
    private const int MaxItems = 5;

    /// <summary>The body was clicked (open the palette).</summary>
    public event Action? OpenRequested;

    /// <summary>The × was clicked.</summary>
    public event Action? Dismissed;

    public DigestCard()
    {
        Title = "Remembar summary";
        WindowDecorations = WindowDecorations.None;
        WindowStartupLocation = WindowStartupLocation.Manual;
        CanResize = false;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Width = WidthDip;
        SizeToContent = SizeToContent.Height;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
    }

    /// <summary>Fills the card for <paramref name="digest"/> (an empty one reads "Nothing due").</summary>
    public void SetDigest(Digest digest, DateTime nowLocal)
    {
        DateOnly today = DateOnly.FromDateTime(nowLocal);
        var lines = new StackPanel { Spacing = 5, Margin = new Thickness(0, 8, 0, 0) };
        var items = digest.Overdue.Select(t => (t, ThemeTokens.Danger))
            .Concat(digest.DueToday.Select(t => (t, ThemeTokens.Warning)))
            .Concat(digest.ComingUp.Select(t => (t, ThemeTokens.TextMuted)))
            .ToList();
        foreach ((TodoItem item, string token) in items.Take(MaxItems))
        {
            var title = new TextBlock { Text = item.Title, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Ui.Brush(ThemeTokens.TextPrimary), FontSize = 12.5 };
            var due = new TextBlock { Text = DueFormat.Due(item, today, CultureInfo.CurrentCulture), Foreground = Ui.Brush(token), FontSize = 12, Margin = new Thickness(10, 0, 0, 0) };
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { title, due } };
            Grid.SetColumn(due, 1);
            lines.Children.Add(row);
        }
        if (items.Count > MaxItems) lines.Children.Add(Ui.Muted($"+{items.Count - MaxItems} more", 11.5));
        if (items.Count == 0) lines.Children.Add(Ui.Muted("No overdue, due-today or coming-up to-dos."));

        Button close = Ui.IconButton(Icons.Close, "Dismiss", () => Dismissed?.Invoke(), 13);
        close.Padding = new Thickness(4);
        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            Children =
            {
                Ui.Icon(Icons.Bell, 15, digest.Overdue.Count > 0 ? ThemeTokens.Danger : ThemeTokens.Accent),
            },
        };
        var headline = new TextBlock
        {
            Text = digest.IsEmpty ? "Nothing due" : digest.Headline,
            FontWeight = FontWeight.SemiBold,
            Foreground = Ui.Brush(ThemeTokens.TextTitle),
            Margin = new Thickness(8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Grid.SetColumn(headline, 1);
        Grid.SetColumn(close, 2);
        header.Children.Add(headline);
        header.Children.Add(close);

        var body = new Border
        {
            Margin = new Thickness(10),
            Padding = new Thickness(14, 10, 10, 12),
            CornerRadius = new CornerRadius(10),
            Background = Ui.Brush(ThemeTokens.Overlay),
            BorderBrush = Ui.Brush(ThemeTokens.Border),
            BorderThickness = new Thickness(1),
            BoxShadow = BoxShadows.Parse("0 6 18 0 #4D000000"),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = new StackPanel { Children = { header, lines } },
        };
        body.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(body).Properties.IsLeftButtonPressed) OpenRequested?.Invoke();
        };
        Content = body;
    }
}
