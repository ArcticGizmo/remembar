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
/// The Remembar window: a slim title bar (the mark, the tabs, "+ New task", and the gear for Settings at the right,
/// ochre's layout) over the active view. Today there's one tab, Tasks; Kanban joins it next. One window per virtual
/// desktop (see <see cref="MainWindowHost"/>), every instance sharing the one store.
/// </summary>
/// <remarks>Keys: Ctrl+N new task, Ctrl+, settings, Esc from a task back to the list.</remarks>
internal sealed class MainWindow : Window
{
    private readonly IAppShell _shell;
    private readonly ContentControl _view = new();
    private readonly TasksView _tasks;
    private readonly Dictionary<MainPage, Border> _tabs = [];
    private readonly TextBlock _taskCount;
    private readonly Button _gear;
    private MainPage _current = (MainPage)(-1);

    public MainWindow(IAppShell shell)
    {
        _shell = shell;
        Title = DevChrome.Active ? "Remembar (dev)" : "Remembar";
        Icon = DevChrome.AppWindowIcon();
        Width = 900;
        Height = 680;
        MinWidth = 560;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Ui.Brush(ThemeTokens.Surface);

        _tasks = new TasksView(shell);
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
            Children = { Tab(MainPage.Tasks, "Tasks", _taskCount) },
        };

        var newTask = new Button
        {
            Padding = new Thickness(10, 5),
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
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto,Auto"),
            Children = { brand, tabs, newTask, _gear },
        };
        Grid.SetColumn(tabs, 1);
        Grid.SetColumn(newTask, 3);
        Grid.SetColumn(_gear, 4);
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
        _shell.Store.Changed += UpdateCount;
        Closed += (_, _) =>
        {
            _shell.Store.Changed -= UpdateCount;
            _tasks.Detach();
        };
        UpdateCount();
        Navigate(MainPage.Tasks);
    }

    /// <summary>Shows <paramref name="page"/>; on Tasks, opens <paramref name="itemId"/> in the editor when given.</summary>
    public void Navigate(MainPage page, string? itemId = null)
    {
        if (page != _current)
        {
            _current = page;
            // Settings is rebuilt on each visit, so it shows the current settings (another window may have changed them).
            _view.Content = page == MainPage.Settings ? new SettingsPage(_shell) : _tasks;
            foreach ((MainPage p, Border tab) in _tabs) PaintTab(tab, p == page);
            _gear.Background = page == MainPage.Settings ? Ui.Brush(ThemeTokens.NavItemActiveBg) : Brushes.Transparent;
        }
        if (page == MainPage.Tasks)
        {
            if (itemId is not null) _tasks.Open(itemId);
            else if (_tasks.IsEditing) _tasks.ShowList();
        }
    }

    /// <summary>Opens a blank task in the editor.</summary>
    public void NewTask()
    {
        Navigate(MainPage.Tasks);
        _tasks.NewTask();
    }

    /// <summary>Headless render only.</summary>
    internal TasksView Tasks => _tasks;

    /// <summary>The reminder tick: buckets and due labels depend on the clock.</summary>
    public void Refresh()
    {
        UpdateCount();
        if (_current == MainPage.Tasks) _tasks.Refresh();
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        if (ctrl && e.Key == Key.N) { NewTask(); e.Handled = true; }
        else if (ctrl && e.Key == Key.OemComma) { Navigate(MainPage.Settings); e.Handled = true; }
        else if (e.Key == Key.Escape && _current == MainPage.Tasks && _tasks.Back()) e.Handled = true;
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
