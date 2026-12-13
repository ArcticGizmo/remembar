using ArcticGizmo.Avalonia.Palette;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Remembar.App.Services;
using Remembar.Claude;
using Remembar.Settings;

namespace Remembar.App.Views;

/// <summary>
/// Settings → Claude: the Claude Code config dirs (accounts) Remembar finds sessions in, each with a name of the
/// user's choosing; "Add a folder…" for another; and "Import from perch", which copies perch's dirs and names over
/// (it never changes perch's). The primary (<c>~/.claude</c>) is always there and can't be removed; while
/// <c>CLAUDE_CONFIG_DIR</c> is set it's the only one, as Claude Code itself would see things.
/// </summary>
internal sealed class ClaudeSettingsCard : StackPanel
{
    private readonly IAppShell _shell;
    private readonly TextBlock _status;

    public ClaudeSettingsCard(IAppShell shell)
    {
        _shell = shell;
        Spacing = 6;
        _status = new TextBlock { FontSize = 11.5, Foreground = Ui.Brush(ThemeTokens.TextMuted), TextWrapping = TextWrapping.Wrap, IsVisible = false };
        Build();
    }

    private void Build()
    {
        Children.Clear();
        ClaudeConfigSet set = _shell.ClaudeConfigs();
        Children.Add(Ui.Muted("Claude Code keeps each account's sessions in its own config folder. Remembar looks in these to link sessions to your tasks. Name them so you can tell them apart.", 11.5));
        if (set.IsPinned)
            Children.Add(new TextBlock
            {
                Text = "CLAUDE_CONFIG_DIR is set, so only that folder is used (as Claude Code itself would).",
                FontSize = 11.5,
                Foreground = Ui.Brush(ThemeTokens.Warning),
                TextWrapping = TextWrapping.Wrap,
            });
        Children.Add(new Border { Height = 4 });
        foreach (ClaudeConfigDir dir in set.All) Children.Add(Row(set, dir));
        Children.Add(new Border { Height = 4 });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (!set.IsPinned) buttons.Children.Add(Ui.TextButton("Add a folder…", AddFolder));
        if (!set.IsPinned && _shell.Perch() is { } perch)
        {
            Button import = Ui.TextButton("Import from perch", () => Import(perch));
            ToolTip.SetTip(import, "Copies the config folders and names perch knows about. Perch isn't changed.");
            buttons.Children.Add(import);
        }
        if (buttons.Children.Count > 0) Children.Add(buttons);
        Children.Add(_status);

        // With perch installed, a stopped session can open through it.
        if (_shell.Sessions.PerchInstalled)
        {
            SessionOpener[] openers = [SessionOpener.Terminal, SessionOpener.PerchTerminal, SessionOpener.PerchWindow];
            var opener = new ComboBox
            {
                ItemsSource = new[] { "Windows Terminal", "A terminal, through perch", "A perch window" },
                SelectedIndex = Math.Max(0, Array.IndexOf(openers, _shell.Settings.OpenSessionsWith)),
                MinWidth = 220,
            };
            opener.SelectionChanged += (_, _) =>
            {
                if (opener.SelectedIndex < 0) return;
                _shell.Settings.OpenSessionsWith = openers[opener.SelectedIndex];
                _shell.SaveSettings();
            };
            Children.Add(new Border { Height = 8 });
            Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 12,
                Children =
                {
                    new TextBlock { Text = "Resume a session in", VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.Brush(ThemeTokens.TextPrimary) },
                    opener,
                },
            });
            Children.Add(Ui.Muted("What ▶ does on a linked session that isn't running. A running one can always be brought forward through perch.", 11.5));
        }
    }

    // A name box (its default name as the placeholder), the folder, and a remove button for anything but the primary.
    private Control Row(ClaudeConfigSet set, ClaudeConfigDir dir)
    {
        var name = new TextBox
        {
            Text = dir.Label ?? "",
            PlaceholderText = (dir with { Label = null }).DisplayName,
            Width = 170,
            VerticalAlignment = VerticalAlignment.Center,
        };
        void Commit()
        {
            string label = name.Text?.Trim() ?? "";
            if (label == (dir.Label ?? "")) return;
            List<ConfigDirLabel> labels = _shell.Settings.ClaudeConfigLabels;
            labels.RemoveAll(l => string.Equals(set.RealKey(l.Path), dir.RealRoot, StringComparison.OrdinalIgnoreCase));
            if (label.Length > 0) labels.Add(new ConfigDirLabel { Path = dir.RealRoot, Label = label });
            _shell.SaveSettings();
            Build();
        }
        name.LostFocus += (_, _) => Commit();
        name.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Commit(); e.Handled = true; }
            else if (e.Key == Key.Escape) { name.Text = dir.Label ?? ""; e.Handled = true; }
        };

        var path = new TextBlock
        {
            Text = dir.Root,
            FontSize = 12,
            Foreground = Ui.Brush(ThemeTokens.TextMuted),
            TextTrimming = TextTrimming.PrefixCharacterEllipsis, // a path keeps its tail
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
        };
        ToolTip.SetTip(path, dir.Root == dir.RealRoot ? dir.Root : $"{dir.Root}\n→ {dir.RealRoot}");

        var row = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(name, Avalonia.Controls.Dock.Left);
        row.Children.Add(name);
        if (dir.IsPrimary)
        {
            var tag = new TextBlock { Text = "Primary", FontSize = 11.5, Foreground = Ui.Brush(ThemeTokens.TextFaint), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 6, 0) };
            DockPanel.SetDock(tag, Avalonia.Controls.Dock.Right);
            row.Children.Add(tag);
        }
        else
        {
            Button remove = Ui.IconButton(Icons.Close, "Stop looking in this folder", () => Remove(set, dir), 14);
            DockPanel.SetDock(remove, Avalonia.Controls.Dock.Right);
            row.Children.Add(remove);
        }
        row.Children.Add(path);
        return row;
    }

    private void Remove(ClaudeConfigSet set, ClaudeConfigDir dir)
    {
        _shell.Settings.ClaudeConfigDirs.RemoveAll(d => string.Equals(set.RealKey(d), dir.RealRoot, StringComparison.OrdinalIgnoreCase));
        _shell.SaveSettings();
        Build();
        Say($"Stopped looking in {dir.DisplayName}. Its sessions are untouched.");
    }

    private async void AddFolder()
    {
        try
        {
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanPickFolder: true } storage) return;
            IReadOnlyList<IStorageFolder> picked = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Choose a Claude config folder",
                AllowMultiple = false,
            });
            if (picked.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;

            ClaudeConfigSet set = _shell.ClaudeConfigs();
            if (set.ForRoot(path) is { } known)
            {
                Say($"That folder is already here, as {known.DisplayName}.");
                return;
            }
            _shell.Settings.ClaudeConfigDirs.Add(path);
            _shell.SaveSettings();
            Build();
            bool looksLikeClaude = Directory.Exists(Path.Combine(path, "projects")) || Directory.Exists(Path.Combine(path, "sessions"));
            Say(looksLikeClaude ? $"Added {Path.GetFileName(path)}." : $"Added {Path.GetFileName(path)}, though it has no Claude sessions in it yet.");
        }
        catch (Exception ex)
        {
            Diagnostics.Swallowed(ex, "ClaudeSettingsCard.AddFolder");
        }
    }

    private void Import(PerchClaudeConfig perch)
    {
        ClaudeConfigSet set = _shell.ClaudeConfigs();
        (int dirs, int labels) = ConfigDirImport.Merge(_shell.Settings.ClaudeConfigDirs, _shell.Settings.ClaudeConfigLabels, perch, set.Primary.Root);
        if (dirs + labels > 0) _shell.SaveSettings();
        Build();
        Say(dirs + labels == 0 ? "Nothing new in perch: you have everything it knows."
            : $"From perch: {Count(dirs, "folder")} and {Count(labels, "name")}.");
    }

    private static string Count(int n, string noun) => n == 1 ? $"1 {noun}" : $"{n} {noun}s";

    private void Say(string text)
    {
        _status.Text = text;
        _status.IsVisible = true;
    }

    /// <summary>For the headless renderer: shows a status line as if an action had just run.</summary>
    internal void PoseStatus(string text) => Say(text);
}
