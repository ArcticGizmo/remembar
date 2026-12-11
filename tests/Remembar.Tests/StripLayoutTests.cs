using System.Text.Json;
using Remembar.Settings;
using Remembar.Strip;

namespace Remembar.Tests;

public class StripLayoutTests
{
    // A 1920×1080 primary at 100% with a 40px taskbar, and a 2560×1440 at 150% to its right.
    private static readonly ScreenInfo Primary = new(new(0, 0, 1920, 1080), new(0, 0, 1920, 1040), 1.0, true);
    private static readonly ScreenInfo Second = new(new(1920, 0, 2560, 1440), new(1920, 0, 2560, 1400), 1.5, false);
    private static readonly ScreenInfo[] Both = [Primary, Second];
    private const double Long = 100, Short = 34;

    [Fact]
    public void Default_is_the_primary_right_edge_a_third_down()
    {
        (ScreenInfo s, int x, int y, int w, int h) = StripLayout.Resolve(null, Both, Long, Short);
        Assert.Equal(Primary, s);
        Assert.Equal((1920 - 34, (int)Math.Round((1040 - 100) * 0.3), 34, 100), (x, y, w, h));
    }

    [Theory]
    [InlineData(5, 500, StripEdge.Left)]
    [InlineData(1910, 500, StripEdge.Right)]
    [InlineData(900, 8, StripEdge.Top)]
    [InlineData(900, 1030, StripEdge.Bottom)]
    public void A_drop_snaps_to_the_nearest_edge(int px, int py, StripEdge edge) =>
        Assert.Equal(edge, StripLayout.FromDrop(px, py, _ => Long, Both).Edge);

    [Fact]
    public void A_drop_near_the_bottom_of_the_left_edge_anchors_to_the_bottom()
    {
        StripPlacement p = StripLayout.FromDrop(pointerX: 10, pointerY: 930, _ => Long, Both);
        Assert.Equal(StripEdge.Left, p.Edge);
        Assert.Equal(StripAnchor.End, p.Anchor);
        Assert.Equal(60, p.OffsetDip); // centred on 930 → top 880, bottom 980, 60 above the 1040 working-area bottom

        (_, int x, int y, int w, int h) = StripLayout.Resolve(p, Both, Long, Short);
        Assert.Equal((0, 880, 34, 100), (x, y, w, h));
    }

    [Fact]
    public void On_the_top_and_bottom_edges_the_strip_lies_flat()
    {
        StripPlacement top = StripLayout.FromDrop(pointerX: 600, pointerY: 5, _ => Long, Both);
        (_, int x, int y, int w, int h) = StripLayout.Resolve(top, Both, Long, Short);
        Assert.Equal((550, 0, 100, 34), (x, y, w, h));

        StripPlacement bottom = StripLayout.FromDrop(pointerX: 1800, pointerY: 1035, _ => Long, Both);
        Assert.Equal(StripAnchor.End, bottom.Anchor);
        (_, x, y, w, h) = StripLayout.Resolve(bottom, Both, Long, Short);
        Assert.Equal((1750, 1040 - 34, 100, 34), (x, y, w, h)); // centred on 1800, measured from the right end
    }

    [Fact]
    public void A_drop_on_the_second_monitor_stores_dips_and_survives_its_scale()
    {
        StripPlacement p = StripLayout.FromDrop(pointerX: 4470, pointerY: 300, _ => Long, Both);
        Assert.Equal(StripEdge.Right, p.Edge);
        Assert.Equal(StripAnchor.Start, p.Anchor);
        Assert.Equal(150, p.OffsetDip); // 100 DIP long = 150px; centred on 300 → top at 225px = 150 DIP
        Assert.Equal(Second.Bounds, p.Monitor);

        (ScreenInfo s, int x, int y, int w, int h) = StripLayout.Resolve(p, Both, Long, Short);
        Assert.Equal(Second, s);
        Assert.Equal((1920 + 2560 - 51, 225, 51, 150), (x, y, w, h)); // 34×100 DIP at 1.5×
    }

    [Fact]
    public void A_missing_monitor_falls_back_to_the_most_overlapping_then_the_nearest()
    {
        Assert.Equal(Second, StripLayout.PickScreen(new ScreenRect(1920, 0, 1920, 1080), Both));
        Assert.Equal(Primary, StripLayout.PickScreen(new ScreenRect(-5000, 0, 1000, 1000), Both)); // off to the left
        Assert.Equal(Second, StripLayout.PickScreen(new ScreenRect(4480, 0, 1920, 1080), Both)); // off to the right
        Assert.Equal(Second, StripLayout.PickScreen(new ScreenRect(3000, -1440, 1920, 1440), Both)); // above the second
    }

    [Fact]
    public void A_strip_whose_monitor_has_gone_comes_back_by_the_shortest_path()
    {
        // It sat on the left edge of a monitor to the right of the second, 600 px down. That monitor is gone: it lands on
        // the nearest screen (the second), on its left edge, still about 600 px down, not at the primary's default spot.
        var p = new StripPlacement { Edge = StripEdge.Left, Anchor = StripAnchor.Start, OffsetDip = 400, MonitorX = 4480, MonitorY = 0, MonitorWidth = 1920, MonitorHeight = 1080 };
        (ScreenInfo s, int x, int y, _, _) = StripLayout.Resolve(p, Both, Long, Short);
        Assert.Equal(Second, s);
        Assert.Equal(1920, x);
        Assert.Equal(600, y); // 400 DIP at the second's 1.5×
    }

    [Fact]
    public void A_lost_strip_far_down_is_clamped_onto_the_nearest_screen()
    {
        var p = new StripPlacement { Edge = StripEdge.Right, Anchor = StripAnchor.Start, OffsetDip = 100, MonitorX = -1920, MonitorY = 2000, MonitorWidth = 1920, MonitorHeight = 1080 };
        (ScreenInfo s, int x, int y, int w, int h) = StripLayout.Resolve(p, Both, Long, Short);
        Assert.Equal(Primary, s);
        Assert.Equal((1920 - 34, 1040 - 100), (x, y)); // the bottom of the primary's right edge: the nearest it can be
    }

    [Theory]
    [InlineData(10, 10, 10, 10)] // already inside
    [InlineData(1900, 10, 1920 - 34, 10)] // hanging off the right
    [InlineData(-20, 500, 0, 500)] // off the left
    [InlineData(500, 1030, 500, 1040 - 100)] // into the taskbar
    [InlineData(-50, -50, 0, 0)] // off a corner: both ways at once
    public void KeepInside_moves_the_least_distance(int x, int y, int wantX, int wantY) =>
        Assert.Equal(new ScreenRect(wantX, wantY, 34, 100), StripLayout.KeepInside(new ScreenRect(x, y, 34, 100), Primary.WorkingArea));

    [Fact]
    public void A_stored_offset_is_clamped_inside_the_working_area()
    {
        var p = new StripPlacement { Edge = StripEdge.Right, Anchor = StripAnchor.Start, OffsetDip = 5000, MonitorWidth = 1920, MonitorHeight = 1080 };
        (_, _, int y, _, _) = StripLayout.Resolve(p, Both, Long, Short);
        Assert.Equal(1040 - 100, y);
    }

    [Fact]
    public void Settings_written_before_horizontal_edges_still_read()
    {
        string old = """{ "stripPlacement": { "edge": "Left", "anchor": "Bottom", "offsetDip": 60 } }""";
        string path = Path.Combine(Path.GetTempPath(), "remembar-settings-" + Guid.NewGuid().ToString("n") + ".json");
        File.WriteAllText(path, old);
        try
        {
            AppSettings s = new SettingsStore(path).Load();
            Assert.Equal(StripEdge.Left, s.StripPlacement!.Edge);
            Assert.Equal(StripAnchor.End, s.StripPlacement.Anchor);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void The_drag_preview_lands_where_the_drop_would()
    {
        // Near the top of the second monitor: flat on its top edge, at its 150% scale, in its working area.
        static double longDip(StripEdge e) => StripPlacement.IsHorizontal(e) ? 200 : 120;
        var (placement, screen, rect) = StripLayout.Preview(3000, 30, longDip, Short, Both);
        Assert.Equal(StripEdge.Top, placement.Edge);
        Assert.Equal(Second, screen);
        Assert.Equal((300, 51), (rect.Width, rect.Height)); // flat: the long side runs along the edge
        Assert.Equal(0, rect.Y);
        (ScreenInfo s2, int x, int y, int w, int h) = StripLayout.Resolve(StripLayout.FromDrop(3000, 30, longDip, Both), Both, 200, Short);
        Assert.Equal((s2, new ScreenRect(x, y, w, h)), (screen, rect));
    }

    [Theory]
    [InlineData(StripEdge.Left, 0, 0, 4, 1040)]
    [InlineData(StripEdge.Right, 1916, 0, 4, 1040)]
    [InlineData(StripEdge.Top, 0, 0, 1920, 4)]
    [InlineData(StripEdge.Bottom, 0, 1036, 1920, 4)] // the working area's bottom, above the taskbar
    public void The_edge_band_runs_along_the_working_area(StripEdge edge, int x, int y, int w, int h) =>
        Assert.Equal(new ScreenRect(x, y, w, h), StripLayout.EdgeBand(Primary, edge, 4));
}
