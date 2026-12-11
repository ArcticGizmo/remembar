using ArcticGizmo.Avalonia.Palette;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Remembar.App.Services;

namespace Remembar.App.Views;

/// <summary>
/// The Remembar window: a slim title bar (the mark, the Tasks and Kanban tabs, search, "+ New task", and the gear for
/// Settings at the right, ochre's layout) over the active view. A task opens full view over whichever tab you were on,
/// and its back link returns there. One window per virtual desktop (see <see cref="MainWindowHost"/>), every instance
/// sharing the one store.
/// </summary>
/// <remarks>Keys: Ctrl+N new task, Ctrl+F search, Ctrl+, settings, Esc from a task back to its tab (or clears search).</remarks>
internal sealed class MainWindow : Window
{
    private readonly IAppShell _shell;
    private readonly ContentControl _view = new();
    private readonly TasksView _tasks;
    private readonly KanbanView _board;
    private readonly Dictionary<MainPage, Border> _tabs = [];
    private readonly TextBlock _taskCount;
    private readonly TextBox _search;
    private readonly Button _gear;
    private MainPage _current = (MainPage)(-1);
    private ItemEditor? _editor;

    public MainWindow(IAppShell shell)
    {
        _shell = shell;
        Title = DevChrome.Active ? "Remembar (dev)" : "Remembar";
        Icon = DevChrome.AppWindowIcon();
        Width = 1040;
        Height = 700;
        MinWidth = 640;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Ui.Brush(ThemeTokens.Surface);

        _tasks = new TasksView(shell, OpenTask);
        _board = new KanbanView(shell, OpenTask);
        _taskCount = new TextBlock { FontSize = 12, Foreground = Ui.Brush(ThemeTokens.TextMuted), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };

        var brand = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new Image { Source = new Bitmap(AssetLoader.Open(new Uri("avares://remembar/Assets/icon.png"))), Width = 18, Height = 18 },
                new TextBlock { Text = "Remembar", FontWeight = FontWeight.SemiBold, Foreground = Ui.Brush(ThemeTokens.TextTitle), VerticalAlignment = VerticalAlignment.Center },
            },
        };
        var tabs = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            Margin = new Thickness(16, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Children = { Tab(MainPage.Tasks, "Tasks", _taskCount), Tab(MainPage.Kanban, "Kanban") },
        };

        _search = new TextBox
        {
            PlaceholderText = "Search tasks (Ctrl+F)",
            Width = 220,
            VerticalAlignment = VerticalAlignment.Center,
            InnerLeftContent = new Border { Margin = new Thickness(8, 0, 0, 0), Child = Ui.Icon(Icons.Search, 14) },
            Padding = new Thickness(6, 5),
        };
        _search.TextChanged += (_, _) => ApplySearch();

        var newTask = new Button
        {
            Padding = new Thickness(10, 5),
            Margin = new Thickness(8, 0, 0, 0),
            Cursor = new Cursor(StandardCursorType.Hand),
            VerticalAlignment = VerticalAlignment.Center,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children = { Ui.Icon(Icons.Add, 14, ThemeTokens.TextPrimary), new TextBlock { Text = "New task" } },
            },
        };
        ToolTip.SetTip(newTask, "New task (Ctrl+N)");
        newTask.Click += (_, _) => NewTask();

        _gear = Ui.IconButton(Icons.Settings, "Settings (Ctrl+,)", () => Navigate(_current == MainPage.Settings ? MainPage.Tasks : MainPage.Settings), 17);
        _gear.Margin = new Thickness(6, 0, 0, 0);

        var bar = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto,Auto,Auto"),
            Children = { brand, tabs, _search, newTask, _gear },
        };
        Grid.SetColumn(tabs, 1);
        Grid.SetColumn(_search, 3);
        Grid.SetColumn(newTask, 4);
        Grid.SetColumn(_gear, 5);
        var titleBar = new Border
        {
            Padding = new Thickness(14, 8, 10, 8),
            BorderBrush = Ui.Brush(ThemeTokens.Separator),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Background = Ui.Brush(ThemeTokens.NavBackground),
            Child = bar,
        };

        var root = new DockPanel();
        DockPanel.SetDock(titleBar, Dock.Top);
        root.Children.Add(titleBar);
        root.Children.Add(_view);
        Content = root;

        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        _shell.Store.Changed += OnStoreChanged;
        Closed += (_, _) =>
        {
            _shell.Store.Changed -= OnStoreChanged;
            _tasks.Detach();
            _board.Detach();
        };
        UpdateCount();
        Navigate(MainPage.Tasks);
    }

    /// <summary>Shows <paramref name="page"/>; with <paramref name="itemId"/>, opens that task over it.</summary>
    public void Navigate(MainPage page, string? itemId = null)
    {
        _editor = null;
        if (page != _current)
        {
            _current = page;
            foreach ((MainPage p, Border tab) in _tabs) PaintTab(tab, p == page);
            _gear.Background = page == MainPage.Settings ? Ui.Brush(ThemeTokens.NavItemActiveBg) : Brushes.Transparent;
        }
        _view.Content = page switch
        {
            MainPage.Kanban => _board,
            // Settings is rebuilt on each visit, so it shows the current settings (another window may have changed them).
            MainPage.Settings => new SettingsPage(_shell),
            _ => _tasks,
        };
        if (itemId is not null && page != MainPage.Settings) OpenTask(itemId);
    }

    /// <summary>Opens a task full view over the current tab; its back link (or Esc) returns to the tab.</summary>
    public void OpenTask(string id)
    {
        if (_shell.Store.Get(id) is not { } item) return;
        if (_current == MainPage.Settings) Navigate(MainPage.Tasks);
        MainPage from = _current;
        ShowEditor(new ItemEditor(_shell, item, () => BackFromEditor(from, id)));
    }

    /// <summary>Opens a blank task over the current tab.</summary>
    public void NewTask()
    {
        if (_current == MainPage.Settings) Navigate(MainPage.Tasks);
        MainPage from = _current;
        ShowEditor(new ItemEditor(_shell, null, () => BackFromEditor(from, null)));
    }

    private void ShowEditor(ItemEditor editor)
    {
        _editor = editor;
        _view.Content = editor;
    }

    private void BackFromEditor(MainPage page, string? cameFrom)
    {
        Navigate(page);
        if (page == MainPage.Tasks) _tasks.Highlight(cameFrom);
    }

    /// <summary>The reminder tick: buckets, due labels and the board's two-day Done window depend on the clock.</summary>
    public void Refresh()
    {
        UpdateCount();
        if (_editor is not null) return;
        if (_current == MainPage.Tasks) _tasks.Refresh();
        else if (_current == MainPage.Kanban) _board.Refresh();
    }

    /// <summary>Headless render only.</summary>
    internal TasksView Tasks => _tasks;

    /// <summary>Headless render only: types into the search box.</summary>
    internal void PoseSearch(string text) => _search.Text = text;

    private void ApplySearch()
    {
        string q = _search.Text ?? "";
        _tasks.SetQuery(q);
        _board.SetQuery(q);
        if (_editor is not null) Navigate(_current); // searching from inside a task returns to its tab to show results
    }

    private void OnStoreChanged()
    {
        UpdateCount();
        // The open task was deleted elsewhere (another window, quick add): nothing left to edit.
        if (_editor?.ItemId is { } id && _shell.Store.Get(id) is null) Navigate(_current);
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        if (ctrl && e.Key == Key.N) { NewTask(); e.Handled = true; }
        else if (ctrl && e.Key == Key.F) { _search.Focus(); _search.SelectAll(); e.Handled = true; }
        else if (ctrl && e.Key == Key.OemComma) { Navigate(MainPage.Settings); e.Handled = true; }
        else if (e.Key == Key.Escape)
        {
            if (_editor is not null) { _editor.Leave(); e.Handled = true; }
            else if (!string.IsNullOrEmpty(_search.Text)) { _search.Text = ""; e.Handled = true; }
        }
    }

    private void UpdateCount()
    {
        int outstanding = _shell.Store.All.Count(t => !t.Completed);
        _taskCount.Text = outstanding == 0 ? "" : outstanding.ToString();
    }

    private Border Tab(MainPage page, string label, Control? trailing = null)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Children = { new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center } } };
        if (trailing is not null) content.Children.Add(trailing);
        var tab = new Border
        {
            Padding = new Thickness(12, 5),
            CornerRadius = new CornerRadius(6),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = content,
        };
        tab.PointerEntered += (_, _) => { if (page != _current) tab.Background = Ui.Brush(ThemeTokens.SurfaceRaisedHover); };
        tab.PointerExited += (_, _) => PaintTab(tab, page == _current);
        tab.PointerPressed += (_, _) => Navigate(page);
        _tabs[page] = tab;
        PaintTab(tab, false);
        return tab;
    }

    private static void PaintTab(Border tab, bool on)
    {
        tab.Background = on ? Ui.Brush(ThemeTokens.NavItemActiveBg) : Brushes.Transparent;
        if (tab.Child is StackPanel { Children: [TextBlock label, ..] })
        {
            label.Foreground = Ui.Brush(on ? ThemeTokens.NavItemActiveText : ThemeTokens.TextMuted);
            label.FontWeight = on ? FontWeight.SemiBold : FontWeight.Normal;
        }
    }
}
