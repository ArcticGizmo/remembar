using System.Globalization;
using ArcticGizmo.Avalonia.Palette;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Remembar.App.Services;
using Remembar.Todos;

namespace Remembar.App.Views;

/// <summary>Completed items, newest first, each with Reopen and Delete, and a "Clear all" for the lot.</summary>
internal sealed class CompletedPage : DockPanel
{
    private readonly IAppShell _shell;
    private readonly StackPanel _list = new() { Margin = new Thickness(12, 0, 12, 16) };
    private readonly Button _clearAll;

    public CompletedPage(IAppShell shell)
    {
        _shell = shell;
        _clearAll = Ui.TextButton("Clear all", ClearAll, danger: true);
        _clearAll.HorizontalAlignment = HorizontalAlignment.Right;
        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Margin = new Thickness(20, 18, 20, 8),
            Children = { Ui.Heading("Completed"), _clearAll },
        };
        Grid.SetColumn(_clearAll, 1);
        SetDock(header, Dock.Top);
        Children.Add(header);
        Children.Add(new ScrollViewer
        {
            Content = _list,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        });

        _shell.Store.Changed += Rebuild;
        Rebuild();
    }

    public void Detach() => _shell.Store.Changed -= Rebuild;

    private void Rebuild()
    {
        _list.Children.Clear();
        var done = _shell.Store.All.Where(t => t.Completed).OrderByDescending(t => t.CompletedUtc).ToList();
        _clearAll.IsVisible = done.Count > 0;
        if (done.Count == 0)
        {
            var empty = Ui.Muted("Nothing completed yet.");
            empty.Margin = new Thickness(8, 4);
            _list.Children.Add(empty);
            return;
        }

        foreach (TodoItem item in done)
        {
            var title = new TextBlock
            {
                Text = item.Title,
                TextDecorations = TextDecorations.Strikethrough,
                Foreground = Ui.Brush(ThemeTokens.TextMuted),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            string when = item.CompletedUtc is { } c ? ItemEditor.Stamp(c) : "";
            var stamp = new TextBlock { Text = when, FontSize = 12, Foreground = Ui.Brush(ThemeTokens.TextFaint), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0) };
            string id = item.Id;
            Button reopen = Ui.IconButton(Icons.Undo, "Reopen", () => _shell.Store.SetCompleted(id, false), 15);
            Button delete = Ui.IconButton(Icons.Delete, "Delete", () => _shell.Store.Delete(id), 15);

            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto,Auto"), Margin = new Thickness(8, 2) };
            Control check = Ui.Icon(Icons.Done, 16, ThemeTokens.Success);
            check.Margin = new Thickness(0, 0, 10, 0);
            row.Children.Add(check);
            row.Children.Add(title); Grid.SetColumn(title, 1);
            row.Children.Add(stamp); Grid.SetColumn(stamp, 2);
            row.Children.Add(reopen); Grid.SetColumn(reopen, 3);
            row.Children.Add(delete); Grid.SetColumn(delete, 4);
            _list.Children.Add(row);
        }
    }

    // Two clicks: the first arms it ("Click again to clear"), the second (within a few seconds) deletes.
    private bool _armed;

    private void ClearAll()
    {
        if (!_armed)
        {
            _armed = true;
            _clearAll.Content = "Click again to clear";
            Avalonia.Threading.DispatcherTimer.RunOnce(() => { _armed = false; _clearAll.Content = "Clear all"; }, TimeSpan.FromSeconds(4));
            return;
        }
        _armed = false;
        _clearAll.Content = "Clear all";
        _shell.Store.DeleteWhere(t => t.Completed);
    }
}
