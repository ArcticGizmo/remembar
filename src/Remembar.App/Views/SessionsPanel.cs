using System.Globalization;
using ArcticGizmo.Avalonia.Palette;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Remembar.App.Services;
using Remembar.Claude;
using Remembar.Settings;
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
    // What the last jump or open did ("Brought it forward."), until the next one.
    private readonly TextBlock _note = new() { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private bool _resolving;
    private bool _again;

    public SessionsPanel(IAppShell shell, string taskId, ModalHost modal)
    {
        _shell = shell;
        _taskId = taskId;
        _modal = modal;
        Spacing = 4;
        Button link = Ui.TextButton("Link a session", OpenPicker);
        ToolTip.SetTip(link, "Link a Claude Code session to this task: one that's running, or a recent one");
        Button start = Ui.TextButton("Start a session", OpenStart);
        ToolTip.SetTip(start, "Start a new Claude Code session for this task, in a terminal, linked from the start");
        Children.Add(Ui.Caption("Claude sessions"));
        Children.Add(_rows);
        _note.Foreground = Ui.Brush(ThemeTokens.TextMuted);
        Children.Add(_note);
        Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { link, start } });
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
            // Started from here a moment ago: Claude writes nothing until it's up (or until the first prompt).
            string state = DateTime.UtcNow - s.Link.LinkedUtc < TimeSpan.FromMinutes(10) ? "starting…" : "not found on this PC";
            detail = resolved ? $"{folder} · {state}".TrimStart(' ', '·') : folder;
            token = ThemeTokens.TextFaint;
        }

        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        bool perch = _shell.Sessions.PerchInstalled;
        SessionOpener opener = perch ? _shell.Settings.OpenSessionsWith : SessionOpener.Terminal;
        if (now is { Running: true } && perch)
            actions.Children.Add(Ui.IconButton(Icons.OpenWindow, "Jump to it: perch brings its window forward", () => Perch(s, PerchTarget.Window), 15));
        if (now is { Running: false })
        {
            actions.Children.Add(Ui.IconButton(Icons.Doing, opener switch
            {
                SessionOpener.PerchWindow => "Resume it in a perch window",
                SessionOpener.PerchTerminal => "Resume it in a terminal, through perch",
                _ => "Resume it in a terminal",
            }, () => Resume(s, opener), 15));
            if (perch && opener != SessionOpener.PerchWindow)
                actions.Children.Add(Ui.IconButton(Icons.OpenWindow, "Open it in a perch window", () => Perch(s, PerchTarget.Window), 15));
        }
        actions.Children.Add(Ui.IconButton(Icons.Close, "Unlink this session (the session itself is untouched)", () => Unlink(s.Link), 12));
        return SessionRow(name, detail, token, now is { Running: true }, actions,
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

    private void Resume(LinkedSession s, SessionOpener opener)
    {
        if (opener != SessionOpener.Terminal)
        {
            Perch(s, opener == SessionOpener.PerchWindow ? PerchTarget.Window : PerchTarget.Terminal);
            return;
        }
        LaunchResult r = _shell.Sessions.Resume(s);
        if (r.Outcome != Remembar.Platform.LaunchOutcome.Started) ShowProblem("Couldn't resume the session", r);
    }

    // Perch brings it forward if it's running, else opens it at the target; its answer becomes the note.
    private async void Perch(LinkedSession s, PerchTarget target)
    {
        _note.IsVisible = false;
        try
        {
            string? note = await _shell.Sessions.OpenInPerchAsync(s, target);
            _note.Text = note ?? "";
            _note.IsVisible = note is not null;
        }
        catch (Exception ex) { Diagnostics.Swallowed(ex, "SessionsPanel.Perch"); }
    }

    /// <summary>For the headless renderer: a jump to the first running session, and its note.</summary>
    internal void PoseJump()
    {
        if (_shell.Store.Get(_taskId)?.Sessions.FirstOrDefault() is { } link)
            Perch(new LinkedSession(link, null), PerchTarget.Window);
    }

    // A launch that didn't happen: why, and the command to run by hand.
    private void ShowProblem(string title, LaunchResult r)
    {
        string why = r.Outcome switch
        {
            Remembar.Platform.LaunchOutcome.NoClaude => "The claude command isn't on your PATH. Install Claude Code, or run the command below yourself.",
            Remembar.Platform.LaunchOutcome.NoFolder => "Its folder isn't there any more.",
            Remembar.Platform.LaunchOutcome.Unsafe => "The account's folder has characters that can't safely go on a command line. Run the command below yourself.",
            _ => "No terminal would open. Run the command below yourself.",
        };
        var body = new StackPanel { Spacing = 8, Children = { Ui.Muted(why, 12.5) } };
        var buttons = new List<Control>();
        if (r.CopyText.Length > 0 && r.Outcome != Remembar.Platform.LaunchOutcome.NoFolder)
        {
            body.Children.Add(new SelectableTextBlock
            {
                Text = r.CopyText,
                FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Foreground = Ui.Brush(ThemeTokens.TextPrimary),
            });
            buttons.Add(Ui.TextButton("Copy command", () =>
            {
                _ = TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(r.CopyText);
                _modal.Close();
            }, accent: true));
        }
        buttons.Insert(0, Ui.TextButton("Close", () => _modal.Close()));
        _modal.Open(title, body, buttons, Refresh);
    }

    // ── Start ─────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The "Start a session" modal: a folder (recent ones first, or browse), an account (the one last used in
    /// that folder), and an opening prompt seeded from the task, which can be edited or cleared.</summary>
    public void OpenStart() => _ = OpenStartAsync();

    internal async Task OpenStartAsync()
    {
        if (_shell.Store.Get(_taskId) is not { } task) return;
        Remembar.Claude.ClaudeConfigSet set = _shell.Sessions.Accounts();
        var folders = new List<(string Folder, ClaudeConfigDir? Account)>();
        var folder = new ComboBox { MinWidth = 300, MaxWidth = 340, PlaceholderText = "Looking for folders…" };
        var account = new ComboBox
        {
            ItemsSource = set.All.Select(d => d.DisplayName).ToList(),
            SelectedIndex = 0,
            MinWidth = 200,
            IsEnabled = !set.IsPinned && set.All.Count > 1,
        };
        var prompt = new TextBox
        {
            Text = ClaudeCommand.SafePrompt(ClaudeCommand.SeedPrompt(task.Title, task.Notes)) ?? "",
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 70,
            MaxHeight = 140,
            PlaceholderText = "No opening prompt: Claude waits for you",
        };
        var error = new TextBlock { FontSize = 12, Foreground = Ui.Brush(ThemeTokens.Danger), TextWrapping = TextWrapping.Wrap, IsVisible = false };

        void ShowFolders()
        {
            folder.ItemsSource = folders.Select(f => f.Folder).ToList();
            folder.PlaceholderText = folders.Count == 0 ? "Choose a folder…" : null;
            if (folders.Count > 0 && folder.SelectedIndex < 0) folder.SelectedIndex = 0;
        }
        folder.SelectionChanged += (_, _) =>
        {
            // The account last used in that folder, else the primary.
            if (folder.SelectedIndex < 0 || folder.SelectedIndex >= folders.Count || !account.IsEnabled) return;
            ClaudeConfigDir? used = folders[folder.SelectedIndex].Account;
            int i = used is null ? 0 : set.All.ToList().FindIndex(d => string.Equals(d.RealRoot, used.RealRoot, StringComparison.OrdinalIgnoreCase));
            account.SelectedIndex = Math.Max(0, i);
        };

        async void Browse()
        {
            try
            {
                if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanPickFolder: true } storage) return;
                var picked = await storage.OpenFolderPickerAsync(new Avalonia.Platform.Storage.FolderPickerOpenOptions { Title = "Where should the session run?" });
                if (picked.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
                path = path.TrimEnd('\\', '/');
                int known = folders.FindIndex(f => string.Equals(f.Folder, path, StringComparison.OrdinalIgnoreCase));
                if (known < 0) { folders.Insert(0, (path, (ClaudeConfigDir?)null)); known = 0; }
                ShowFolders();
                folder.SelectedIndex = known;
            }
            catch (Exception ex) { Diagnostics.Swallowed(ex, "SessionsPanel.Browse"); }
        }

        void Go()
        {
            if (folder.SelectedIndex < 0 || folder.SelectedIndex >= folders.Count)
            {
                error.Text = "Choose the folder it should run in.";
                error.IsVisible = true;
                return;
            }
            ClaudeConfigDir dir = set.All[Math.Max(0, account.SelectedIndex)];
            LaunchResult r = _shell.Sessions.Start(_taskId, folders[folder.SelectedIndex].Folder, dir, prompt.Text);
            _modal.Close();
            if (r.Outcome != Remembar.Platform.LaunchOutcome.Started) ShowProblem("Couldn't start the session", r);
        }

        var body = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                Ui.Caption("Folder"),
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { folder, Ui.TextButton("Browse…", Browse) } },
                Ui.Caption("Account"),
                account,
                Ui.Caption("Opening prompt"),
                prompt,
                Ui.Muted("It opens in Windows Terminal and is linked to this task straight away. Quotes, % and ; are left out of the prompt, so nothing on the command line can misread it.", 11.5),
                error,
            },
        };
        _modal.Open("Start a Claude session", body,
            [Ui.TextButton("Cancel", () => _modal.Close()), Ui.TextButton("Start", Go, accent: true)], Refresh);

        try { folders.AddRange(await _shell.Sessions.RecentFoldersAsync(_taskId)); }
        catch (Exception ex) { Diagnostics.Swallowed(ex, "SessionsPanel.OpenStart"); }
        if (_modal.IsOpen) ShowFolders();
    }

    /// <summary>For the headless renderer: the fallback shown when there's no claude on PATH.</summary>
    internal void PoseLaunchProblem() => ShowProblem("Couldn't resume the session", new LaunchResult(Remembar.Platform.LaunchOutcome.NoClaude,
        ClaudeCommand.CopyText(@"C:\work\remembar", "--resume aaaaaaaa-1111-4111-8111-111111111111", @"C:\Users\you\.claude-envs\envs\work")));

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
