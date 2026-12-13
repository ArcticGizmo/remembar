using System.Globalization;
using ArcticGizmo.Avalonia.Palette;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Remembar.App.Services;
using Remembar.Claude;
using Remembar.Todos;

namespace Remembar.App.Views;

/// <summary>
/// A task's Claude Code sessions, in its full view: each linked session with its name, folder, account and whether
/// it's running (or gone from this PC), an unlink button, and "Link a session", which opens a picker of the running and
/// recent sessions, filtered as you type. Sessions are read off the UI thread; the rows show what the links remember
/// until the read lands.
/// </summary>
internal sealed class SessionsPanel : StackPanel
{
    private readonly IAppShell _shell;
    private readonly string _taskId;
    private readonly ModalHost _modal;
    private readonly StackPanel _rows = new() { Spacing = 6 };
    private bool _resolving;
    private bool _again;

    public SessionsPanel(IAppShell shell, string taskId, ModalHost modal)
    {
        _shell = shell;
        _taskId = taskId;
        _modal = modal;
        Spacing = 4;
        Button link = Ui.TextButton("Link a session", OpenPicker);
        link.HorizontalAlignment = HorizontalAlignment.Left;
        ToolTip.SetTip(link, "Link a Claude Code session to this task: one that's running, or a recent one");
        Children.Add(Ui.Caption("Claude sessions"));
        Children.Add(_rows);
        Children.Add(link);
    }

    /// <summary>Repaints from the links, then again once the sessions have been read. A refresh asked for while a read is
    /// out runs once more when it lands, rather than piling reads up.</summary>
    public async void Refresh()
    {
        if (_shell.Store.Get(_taskId) is not { } task) return;
        if (_resolving) { _again = true; return; }
        if (_rows.Children.Count == 0) Paint(task.Sessions.Select(l => new LinkedSession(l, null)).ToList(), resolved: false);
        _resolving = true;
        try
        {
            do
            {
                _again = false;
                Paint(await _shell.Sessions.ResolveAsync(_taskId), resolved: true);
            } while (_again);
        }
        catch (Exception ex)
        {
            Diagnostics.Swallowed(ex, "SessionsPanel.Refresh");
        }
        finally { _resolving = false; }
    }

    private void Paint(IReadOnlyList<LinkedSession> sessions, bool resolved)
    {
        _rows.Children.Clear();
        _rows.IsVisible = sessions.Count > 0;
        bool accounts = _shell.Sessions.SeveralAccounts;
        foreach (LinkedSession s in sessions) _rows.Children.Add(Row(s, resolved, accounts));
    }

    private Border Row(LinkedSession s, bool resolved, bool accounts)
    {
        ClaudeSessionInfo? now = s.Now;
        string name = now?.Title is { Length: > 0 } t ? t : s.Link.DisplayName;
        string detail;
        string token;
        if (now is not null)
        {
            detail = SessionText.Detail(now, accounts, DateTime.UtcNow, CultureInfo.CurrentCulture);
            token = now.Running ? ThemeTokens.Success : ThemeTokens.TextMuted;
        }
        else
        {
            string folder = SessionText.Folder(s.Link.Cwd) ?? "";
            detail = resolved ? $"{folder} · not on this PC any more".TrimStart(' ', '·') : folder;
            token = ThemeTokens.TextFaint;
        }

        Button unlink = Ui.IconButton(Icons.Close, "Unlink this session (the session itself is untouched)", () => Unlink(s.Link), 12);
        return SessionRow(name, detail, token, now is { Running: true }, unlink,
            $"Session {s.Link.SessionId}\n{s.Link.Cwd}", missing: resolved && now is null);
    }

    /// <summary>One session as a row: a terminal icon (green while running), its name, and a detail line.</summary>
    private static Border SessionRow(string name, string detail, string token, bool running, Control? trailing, string tip, bool missing = false)
    {
        var text = new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0),
            Children =
            {
                new TextBlock
                {
                    Text = name,
                    Foreground = Ui.Brush(missing ? ThemeTokens.TextMuted : ThemeTokens.TextPrimary),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                },
                new TextBlock
                {
                    Text = detail,
                    FontSize = 11.5,
                    Foreground = Ui.Brush(running ? ThemeTokens.Success : ThemeTokens.TextMuted),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                },
            },
        };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Children = { Ui.Icon(Icons.Terminal, 16, token), text } };
        Grid.SetColumn(text, 1);
        if (trailing is not null)
        {
            Grid.SetColumn(trailing, 2);
            grid.Children.Add(trailing);
        }
        var row = new Border
        {
            Padding = new Thickness(12, 8, 6, 8),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            BorderBrush = Ui.Brush(ThemeTokens.Border),
            Background = Ui.Brush(ThemeTokens.SurfaceSunken),
            Child = grid,
        };
        ToolTip.SetTip(row, tip);
        return row;
    }

    private void Unlink(SessionLink link)
    {
        _shell.Store.UnlinkSession(_taskId, link.SessionId);
        Refresh();
    }

    // ── The picker ────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The "Link a session" modal: a filter box over the running and recent sessions; a click links one.</summary>
    public void OpenPicker() => _ = OpenPickerAsync();

    internal async Task OpenPickerAsync(string? filter = null)
    {
        var search = new TextBox { PlaceholderText = "Filter by name, folder or account", Text = filter ?? "" };
        var list = new StackPanel { Spacing = 6 };
        var status = Ui.Muted("Looking for sessions…", 12);
        var body = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                search,
                status,
                new ScrollViewer { Content = list, MaxHeight = 360, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled },
                Ui.Muted("Missing one? Add its account in Settings → Claude. A session can also link itself: remembar link <task> --session <id>.", 11.5),
            },
        };
        _modal.Open("Link a Claude session", body, [Ui.TextButton("Cancel", () => _modal.Close())], Refresh);
        Dispatcher.UIThread.Post(() => search.Focus(), DispatcherPriority.Background);

        IReadOnlyList<ClaudeSessionInfo> all;
        try { all = await _shell.Sessions.ListAsync(); }
        catch (Exception ex)
        {
            Diagnostics.Swallowed(ex, "SessionsPanel.OpenPicker");
            status.Text = "Couldn't read the sessions.";
            return;
        }
        if (!_modal.IsOpen) return;

        bool accounts = _shell.Sessions.SeveralAccounts;
        void Fill()
        {
            list.Children.Clear();
            HashSet<string> linked = (_shell.Store.Get(_taskId)?.Sessions ?? []).Select(s => s.SessionId).ToHashSet(StringComparer.Ordinal);
            var shown = all.Where(s => SessionText.Matches(s, search.Text)).ToList();
            status.IsVisible = shown.Count == 0;
            status.Text = all.Count == 0 ? "No Claude sessions found on this PC." : "Nothing matches.";
            foreach (ClaudeSessionInfo s in shown) list.Children.Add(Choice(s, linked.Contains(s.SessionId), accounts));
        }
        search.TextChanged += (_, _) => Fill();
        search.KeyDown += (_, e) =>
        {
            // Enter links the only match.
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            var shown = all.Where(s => SessionText.Matches(s, search.Text)).ToList();
            if (shown.Count == 1) Choose(shown[0]);
        };
        Fill();
    }

    private Border Choice(ClaudeSessionInfo s, bool linked, bool accounts)
    {
        Control? tag = linked
            ? new TextBlock { Text = "Linked", FontSize = 11.5, Foreground = Ui.Brush(ThemeTokens.TextFaint), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) }
            : null;
        Border row = SessionRow(s.DisplayName, SessionText.Detail(s, accounts, DateTime.UtcNow, CultureInfo.CurrentCulture),
            s.Running ? ThemeTokens.Success : ThemeTokens.TextMuted, s.Running, tag, $"Session {s.SessionId}\n{s.Cwd}");
        if (linked)
        {
            row.Opacity = 0.6;
            return row;
        }
        row.Cursor = new Cursor(StandardCursorType.Hand);
        row.PointerEntered += (_, _) => row.Background = Ui.Brush(ThemeTokens.SurfaceRaisedHover);
        row.PointerExited += (_, _) => row.Background = Ui.Brush(ThemeTokens.SurfaceSunken);
        row.PointerPressed += (_, e) => { if (e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) Choose(s); };
        return row;
    }

    private void Choose(ClaudeSessionInfo s)
    {
        _shell.Store.LinkSession(_taskId, s.ToLink());
        _modal.Close(); // repaints
    }
}
