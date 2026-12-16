using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using Remembar.App.Views;
using Remembar.Platform;
using Remembar.Reminders;
using Remembar.Strip;
using Remembar.Todos;

namespace Remembar.App.Services;

/// <summary>
/// Owns the strip and its summary card: shows or hides them with the <c>ShowStrip</c> setting, places the strip from
/// the stored <see cref="StripPlacement"/> (and re-places it when monitors change), saves a new placement when it's
/// dragged, keeps its counts current, and steps both aside while a full-screen app is in front of the strip's monitor.
/// </summary>
/// <remarks>
/// <para><b>Following the edge.</b> The strip hangs off its monitor's working area, which moves whenever the taskbar or
/// another app's docked bar (perch's sidebar) grows or shrinks. <see cref="IDisplays"/> reports those changes and
/// reads the monitors live; a burst of change messages settles for <see cref="Settle"/> before the strip re-places.</para>
/// The geometry is <see cref="StripLayout"/> (pure Core, tested). The strip never reserves screen space; it simply
/// floats on top. Full-screen detection is a cheap poll (<see cref="FullscreenPoll"/>), the one thing here that
/// isn't event-driven, because Windows raises no event for "the foreground window went full screen".
/// </remarks>
internal sealed class StripController : IDisposable
{
    private static readonly TimeSpan FullscreenPoll = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(250);

    private readonly IAppShell _shell;
    private readonly IWindowChrome _chrome;
    private readonly IFullscreenDetector _fullscreen;
    private readonly DispatcherTimer _poll;
    private readonly IDisplays _displays;
    private readonly DispatcherTimer _settle;

    private StripWindow? _strip;
    private StripGhost? _ghost;
    private DigestCard? _card;
    // True from ShowDigest until the card is dismissed or clicked. A drag or a full-screen app only *suspends* the
    // card (hides it for now); once the strip is back in place it reappears beside it, wherever that now is.
    private bool _cardWanted;
    private ScreenInfo _screen;
    private StripEdge _edge = StripEdge.Right;
    private PixelRect _stripRect;
    private bool _hiddenForFullscreen;
    private bool _dragging;

    public StripController(IAppShell shell, IWindowChrome chrome, IFullscreenDetector fullscreen, IDisplays displays)
    {
        _shell = shell;
        _chrome = chrome;
        _fullscreen = fullscreen;
        _displays = displays;
        _poll = new DispatcherTimer { Interval = FullscreenPoll };
        _poll.Tick += (_, _) => CheckFullscreen();
        // The messages come in a burst while the shell reshuffles: wait for quiet, then re-place once.
        _settle = new DispatcherTimer { Interval = Settle };
        _settle.Tick += (_, _) =>
        {
            _settle.Stop();
            if (_strip is { IsVisible: true } && !_dragging) Place();
        };
        _displays.Changed += () => Dispatcher.UIThread.Post(() => { _settle.Stop(); _settle.Start(); });
        _displays.Start();
        _shell.Store.Changed += Refresh;
    }

    /// <summary>True while the strip is on screen (enabled and not stepped aside for a full-screen app).</summary>
    public bool IsShowing => _strip is { IsVisible: true };

    /// <summary>Shows or hides the strip to match the setting. Idempotent; called at start-up and on every settings save.</summary>
    public void Apply()
    {
        if (!_shell.Settings.ShowStrip)
        {
            _poll.Stop();
            _strip?.Hide();
            DismissCard();
            return;
        }

        if (_strip is null)
        {
            _strip = new StripWindow();
            _strip.Clicked += () => { DismissCard(); _shell.OpenWindow(MainPage.Tasks); };
            _strip.DragStarted += () => { _dragging = true; SuspendCard(); };
            _strip.Dragging += ShowPreview;
            _strip.DragCancelled += () => { _dragging = false; HidePreview(); Place(); ResumeCard(); };
            _strip.AddRequested += () => { DismissCard(); OpenPalette(); };
            _strip.NoteRequested += () => { DismissCard(); _shell.OpenNewNote(); };
            _strip.MenuRequested += ShowMenu;
            _strip.Dropped += OnDropped;
            _strip.Opened += (_, _) =>
            {
                if (_strip.TryGetPlatformHandle() is { } h) _chrome.MakeToolWindowNoActivate(h.Handle);
            };
            _strip.Screens.Changed += (_, _) => Dispatcher.UIThread.Post(() => { _settle.Stop(); _settle.Start(); });
            // Windows resizes a window that lands on a monitor of another DPI, which can push it past the edge the sums
            // put it against: check again once its real size is known.
            _strip.Resized += (_, _) => Dispatcher.UIThread.Post(KeepInReach, DispatcherPriority.Background);
            _strip.ScalingChanged += (_, _) => Dispatcher.UIThread.Post(KeepInReach, DispatcherPriority.Background);
        }
        Refresh();
        Place();
        if (!_hiddenForFullscreen) _strip.Show();
        _poll.Start();
    }

    /// <summary>Re-reads the counts (store changes, and the reminder tick since buckets move with the clock).</summary>
    public void Refresh()
    {
        if (_strip is null) return;
        var s = _shell.Settings;
        _strip.SetCounts(TodoBuckets.Count(_shell.Store.All.Where(TaskViews.IsMine), DateTime.Now, s.DefaultReminderMinutes, s.AllDayReminderTime));
    }

    /// <summary>Shows the summary card beside the strip. Returns false when the strip isn't showing (the caller then
    /// falls back to a notification).</summary>
    public bool ShowDigest(Digest digest)
    {
        if (!IsShowing || _strip is null) return false;
        if (_card is null)
        {
            _card = new DigestCard();
            _card.OpenRequested += () => { DismissCard(); OpenPalette(); };
            _card.Dismissed += DismissCard;
        }
        _card.SetDigest(digest, DateTime.Now);
        _cardWanted = true;
        ResumeCard();
        return true;
    }

    // ── Placement ─────────────────────────────────────────────────────────────────────────────────────────

    // Live from the OS (fresh working areas); Avalonia's cached list only if that read fails.
    private IReadOnlyList<ScreenInfo> ScreensNow()
    {
        IReadOnlyList<ScreenInfo> live = _displays.Current();
        return live.Count > 0 ? live : AvaloniaScreens();
    }

    private IReadOnlyList<ScreenInfo> AvaloniaScreens() =>
        _strip?.Screens.All.Select(s => new ScreenInfo(
            new ScreenRect(s.Bounds.X, s.Bounds.Y, s.Bounds.Width, s.Bounds.Height),
            new ScreenRect(s.WorkingArea.X, s.WorkingArea.Y, s.WorkingArea.Width, s.WorkingArea.Height),
            s.Scaling, s.IsPrimary)).ToList() ?? [];

    private void Place()
    {
        if (_strip is null) return;
        IReadOnlyList<ScreenInfo> screens = ScreensNow();
        if (screens.Count == 0) return;
        StripPlacement? p = _shell.Settings.StripPlacement;
        _edge = p?.Edge ?? StripEdge.Right;
        (ScreenInfo screen, int x, int y, int w, int h) = StripLayout.Resolve(p, screens, StripWindow.LongDip(_edge), StripWindow.ShortDip);
        _screen = screen;
        _strip.SetEdge(_edge);
        _strip.Position = new PixelPoint(x, y);
        _stripRect = new PixelRect(x, y, w, h);
        PlaceCard();
        Dispatcher.UIThread.Post(KeepInReach, DispatcherPriority.Background);
    }

    // The last word on placement: the strip's real window, nudged the shortest way into its screen's working area if
    // any of it hangs outside (never mid-drag, when it's meant to follow the pointer anywhere).
    private void KeepInReach()
    {
        if (_strip is not { IsVisible: true } || _dragging || _screen.Bounds.Width == 0) return;
        double scale = _strip.DesktopScaling;
        var actual = new ScreenRect(_strip.Position.X, _strip.Position.Y,
            (int)Math.Round(_strip.Bounds.Width * scale), (int)Math.Round(_strip.Bounds.Height * scale));
        ScreenRect inside = StripLayout.KeepInside(actual, _screen.WorkingArea);
        if (inside == actual) return;
        _strip.Position = new PixelPoint(inside.X, inside.Y);
        _stripRect = new PixelRect(inside.X, inside.Y, inside.Width, inside.Height);
        PlaceCard();
    }

    // While dragging: the outline where the strip would land (the right way up for that edge), and the edge itself lit.
    private void ShowPreview(PixelPoint pointer)
    {
        IReadOnlyList<ScreenInfo> screens = ScreensNow();
        if (screens.Count == 0) return;
        (StripPlacement placement, ScreenInfo screen, ScreenRect rect) =
            StripLayout.Preview(pointer.X, pointer.Y, StripWindow.LongDip, StripWindow.ShortDip, screens);
        _ghost ??= Prepared(new StripGhost());
        // The whole edge, the strip's depth deep: the line runs along it and the outline sits in it.
        int depth = StripPlacement.IsHorizontal(placement.Edge) ? rect.Height : rect.Width;
        _ghost.Place(StripLayout.EdgeBand(screen, placement.Edge, depth), rect, screen.Scaling, placement.Edge);
        if (!_ghost.IsVisible)
        {
            _ghost.Show();
            // The strip being dragged stays above its own preview.
            if (_strip is not null) { _strip.Topmost = false; _strip.Topmost = true; }
        }
    }

    private StripGhost Prepared(StripGhost ghost)
    {
        ghost.Opened += (_, _) =>
        {
            if (ghost.TryGetPlatformHandle() is { } h) _chrome.MakeToolWindowNoActivate(h.Handle);
        };
        return ghost;
    }

    private void HidePreview()
    {
        _ghost?.Hide();
    }

    private void OnDropped(PixelPoint pointer)
    {
        _dragging = false;
        HidePreview();
        IReadOnlyList<ScreenInfo> screens = ScreensNow();
        if (screens.Count == 0) return;
        _shell.Settings.StripPlacement = StripLayout.FromDrop(pointer.X, pointer.Y, StripWindow.LongDip, screens);
        Place(); // snap to the edge
        _shell.SaveSettings();
        ResumeCard(); // back beside the strip, on whichever side it now sits
    }

    // On the inside of the strip's edge: beside an upright strip (top-aligned with it), below or above a flat one
    // (left-aligned with it), and always within the working area. The card's own 10 DIP margin holds its shadow.
    private void PlaceCard()
    {
        if (_card is not { IsVisible: true } || _strip is null) return;
        PixelRect strip = _stripRect;
        double s = _screen.Scaling;
        int width = (int)Math.Round(DigestCard.WidthDip * s);
        int height = (int)Math.Round(_card.Bounds.Height * s);
        int gap = (int)Math.Round(2 * s);
        int margin = (int)Math.Round(10 * s);
        ScreenRect wa = _screen.WorkingArea;
        (int x, int y) = _edge switch
        {
            StripEdge.Right => (strip.X - width - gap, strip.Y - margin),
            StripEdge.Left => (strip.Right + gap, strip.Y - margin),
            StripEdge.Top => (strip.X - margin, strip.Bottom + gap),
            _ => (strip.X - margin, strip.Y - height - gap),
        };
        x = Math.Clamp(x, wa.X, Math.Max(wa.X, wa.Right - width));
        y = Math.Clamp(y, wa.Y, Math.Max(wa.Y, wa.Bottom - height));
        _card.Position = new PixelPoint(x, y);
    }

    /// <summary>Shows the card beside the strip if it's still wanted (after ShowDigest, a drop, or full screen ending).</summary>
    private void ResumeCard()
    {
        if (!_cardWanted || _card is null || !IsShowing) return;
        _card.Show();
        if (_card.TryGetPlatformHandle() is { } h) _chrome.MakeToolWindowNoActivate(h.Handle);
        PlaceCard();
        // Its height is only known once laid out (it sizes to its lines), so settle the position after layout too.
        Dispatcher.UIThread.Post(PlaceCard, DispatcherPriority.Background);
    }

    /// <summary>Hides the card for now (a drag, a full-screen app), keeping it wanted.</summary>
    private void SuspendCard() => _card?.Hide();

    /// <summary>The user is done with the card (×, clicked it, clicked the strip, turned the strip off).</summary>
    private void DismissCard()
    {
        _cardWanted = false;
        _card?.Hide();
    }

    // Centred on the screen, exactly as the shortcut opens it, so quick add always appears in the same place.
    private void OpenPalette() => _shell.ShowPalette();

    // ── Full screen ───────────────────────────────────────────────────────────────────────────────────────

    private void CheckFullscreen()
    {
        if (_strip is null || !_shell.Settings.ShowStrip) return;
        bool hide = _fullscreen.FullscreenMonitor() is { } monitor && monitor == _screen.Bounds;
        if (hide == _hiddenForFullscreen) return;
        _hiddenForFullscreen = hide;
        if (hide)
        {
            _strip.Hide();
            SuspendCard();
        }
        else
        {
            _strip.Show();
            Place();
            ResumeCard();
        }
    }

    // ── Menu ──────────────────────────────────────────────────────────────────────────────────────────────

    private void ShowMenu(Control anchor)
    {
        MenuItem Item(string header, Action onClick)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => onClick();
            return item;
        }

        var menu = new ContextMenu
        {
            Items =
            {
                Item("Quick add", OpenPalette),
                Item("Open Remembar", () => _shell.OpenWindow(MainPage.Tasks)),
                Item("Show today's summary", () =>
                {
                    var s = _shell.Settings;
                    ShowDigest(Digest.Build(_shell.Store.All.Where(TaskViews.IsMine), DateTime.Now, s.DefaultReminderMinutes, s.AllDayReminderTime));
                }),
                new Separator(),
                Item("Settings…", () => _shell.OpenWindow(MainPage.Settings)),
                Item("Hide the strip", () => { _shell.Settings.ShowStrip = false; _shell.SaveSettings(); }),
                new Separator(),
                Item("Exit Remembar", _shell.Exit),
            },
        };
        menu.Open(anchor);
    }

    public void Dispose()
    {
        _poll.Stop();
        _settle.Stop();
        _displays.Dispose();
        _shell.Store.Changed -= Refresh;
        _card?.Close();
        _ghost?.Close();
        _strip?.Close();
    }
}
