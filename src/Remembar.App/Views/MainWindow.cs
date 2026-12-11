using ArcticGizmo.Avalonia.Palette;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Remembar.App.Services;
using Remembar.Todos;

namespace Remembar.App.Views;

/// <summary>
/// The full Remembar window: a sidebar (To-dos, Completed, and a cog for Settings at the foot) beside the page.
/// One per virtual desktop (see <see cref="MainWindowHost"/>); every instance shares the one store.
/// </summary>
internal sealed class MainWindow : Window
{
    private readonly IAppShell _shell;
    private readonly ContentControl _page = new();
    private readonly Dictionary<MainPage, Border> _nav = [];
    private readonly TextBlock _todoCount;
    private MainPage _current = (MainPage)(-1);
    private TodosPage? _todos;
    private CompletedPage? _completed;

    public MainWindow(IAppShell shell)
    {
        _shell = shell;
        Title = DevChrome.Active ? "Remembar (dev)" : "Remembar";
        Icon = DevChrome.AppWindowIcon();
        Width = 1000;
        Height = 660;
        MinWidth = 760;
        MinHeight = 460;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Ui.Brush(ThemeTokens.Surface);

        _todoCount = new TextBlock { FontSize = 11.5, Foreground = Ui.Brush(ThemeTokens.TextMuted), VerticalAlignment = VerticalAlignment.Center };

        var brand = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Margin = new Thickness(16, 18, 16, 18),
            Children =
            {
                new Image { Source = new Bitmap(AssetLoader.Open(new Uri("avares://remembar/Assets/icon.png"))), Width = 22, Height = 22 },
                new TextBlock { Text = "Remembar", FontSize = 15, FontWeight = FontWeight.SemiBold, Foreground = Ui.Brush(ThemeTokens.TextTitle), VerticalAlignment = VerticalAlignment.Center },
            },
        };

        var top = new StackPanel
        {
            Spacing = 2,
            Children =
            {
                brand,
                NavItem(MainPage.Todos, Icons.List, "To-dos", _todoCount),
                NavItem(MainPage.Completed, Icons.Done, "Completed"),
            },
        };
        Border settings = NavItem(MainPage.Settings, Icons.Settings, "Settings");
        settings.Margin = new Thickness(8, 0, 8, 12);

        var sidebar = new DockPanel { Width = 200 };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(settings, Dock.Bottom);
        sidebar.Children.Add(top);
        sidebar.Children.Add(settings);
        sidebar.Children.Add(new Panel()); // the fill child, so Settings stays its own height at the foot

        var sideBorder = new Border
        {
            Background = Ui.Brush(ThemeTokens.NavBackground),
            BorderBrush = Ui.Brush(ThemeTokens.Separator),
            BorderThickness = new Thickness(0, 0, 1, 0),
            Child = sidebar,
        };
        var root = new DockPanel();
        DockPanel.SetDock(sideBorder, Dock.Left);
        root.Children.Add(sideBorder);
        root.Children.Add(_page);
        Content = root;

        _shell.Store.Changed += UpdateCount;
        Closed += (_, _) =>
        {
            _shell.Store.Changed -= UpdateCount;
            _todos?.Detach();
            _completed?.Detach();
        };
        UpdateCount();
    }

    /// <summary>Shows <paramref name="page"/>, selecting <paramref name="itemId"/> on the To-dos page when given.</summary>
    public void Navigate(MainPage page, string? itemId = null)
    {
        if (page != _current)
        {
            _current = page;
            _page.Content = page switch
            {
                MainPage.Todos => _todos ??= new TodosPage(_shell),
                MainPage.Completed => _completed ??= new CompletedPage(_shell),
                // Rebuilt on each visit, so it always shows the current settings (another window may have changed them).
                _ => new SettingsPage(_shell),
            };
            foreach ((MainPage p, Border b) in _nav)
                b.Background = p == page ? Ui.Brush(ThemeTokens.NavItemActiveBg) : Brushes.Transparent;
        }
        if (page == MainPage.Todos && itemId is not null) _todos?.Select(itemId);
    }

    /// <summary>The reminder tick: buckets and due labels depend on the clock.</summary>
    public void Refresh()
    {
        UpdateCount();
        if (_current == MainPage.Todos) _todos?.Refresh();
    }

    private void UpdateCount()
    {
        int outstanding = _shell.Store.All.Count(t => !t.Completed);
        _todoCount.Text = outstanding == 0 ? "" : outstanding.ToString();
    }

    private Border NavItem(MainPage page, string icon, string label, Control? trailing = null)
    {
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            Children =
            {
                Ui.Icon(icon, 16, ThemeTokens.NavItemText),
            },
        };
        var text = new TextBlock { Text = label, Margin = new Thickness(10, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.Brush(ThemeTokens.NavItemText) };
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        if (trailing is not null)
        {
            Grid.SetColumn(trailing, 2);
            grid.Children.Add(trailing);
        }

        var item = new Border
        {
            Padding = new Thickness(12, 8),
            Margin = new Thickness(8, 0),
            CornerRadius = new CornerRadius(6),
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = grid,
        };
        item.PointerEntered += (_, _) => { if (page != _current) item.Background = Ui.Brush(ThemeTokens.NavItemHover); };
        item.PointerExited += (_, _) => { if (page != _current) item.Background = Brushes.Transparent; };
        item.PointerPressed += (_, _) => Navigate(page);
        _nav[page] = item;
        return item;
    }
}
