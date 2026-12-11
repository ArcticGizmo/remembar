using Remembar.Strip;

namespace Remembar.Tests;

public class StripLayoutTests
{
    // A 1920×1080 primary at 100% with a 40px taskbar, and a 2560×1440 at 150% to its right.
    private static readonly ScreenInfo Primary = new(new(0, 0, 1920, 1080), new(0, 0, 1920, 1040), 1.0, true);
    private static readonly ScreenInfo Second = new(new(1920, 0, 2560, 1440), new(1920, 0, 2560, 1400), 1.5, false);
    private static readonly ScreenInfo[] Both = [Primary, Second];

    [Fact]
    public void Default_is_the_primary_right_edge_a_third_down()
    {
        (ScreenInfo s, int x, int y) = StripLayout.Resolve(null, Both, 34, 100);
        Assert.Equal(Primary, s);
        Assert.Equal(1920 - 34, x);
        Assert.Equal((int)Math.Round((1040 - 100) * 0.3), y);
    }

    [Fact]
    public void A_drop_snaps_to_the_nearer_edge_and_anchor()
    {
        StripPlacement p = StripLayout.FromDrop(pointerX: 300, pointerY: 900, topY: 880, heightDip: 100, Both);
        Assert.Equal(StripEdge.Left, p.Edge);
        Assert.Equal(StripAnchor.Bottom, p.Anchor);
        Assert.Equal(60, p.OffsetDip); // 1040 - (880 + 100)

        (_, int x, int y) = StripLayout.Resolve(p, Both, 34, 100);
        Assert.Equal(0, x);
        Assert.Equal(880, y);
    }

    [Fact]
    public void A_drop_on_the_second_monitor_stores_dips_and_survives_its_scale()
    {
        StripPlacement p = StripLayout.FromDrop(pointerX: 4400, pointerY: 300, topY: 150, heightDip: 100, Both);
        Assert.Equal(StripEdge.Right, p.Edge);
        Assert.Equal(StripAnchor.Top, p.Anchor);
        Assert.Equal(100, p.OffsetDip); // 150px at 1.5×
        Assert.Equal(Second.Bounds, p.Monitor);

        (ScreenInfo s, int x, int y) = StripLayout.Resolve(p, Both, 34, 100);
        Assert.Equal(Second, s);
        Assert.Equal(1920 + 2560 - 51, x); // 34 DIP at 1.5× = 51px
        Assert.Equal(150, y);
    }

    [Fact]
    public void A_missing_monitor_falls_back_to_the_most_overlapping_then_the_primary()
    {
        var gone = new StripPlacement { MonitorX = 1920, MonitorY = 0, MonitorWidth = 1920, MonitorHeight = 1080, Edge = StripEdge.Left, OffsetDip = 10 };
        Assert.Equal(Second, StripLayout.PickScreen(gone.Monitor, Both)); // the 2560 wide one overlaps it
        var faraway = new StripPlacement { MonitorX = -5000, MonitorY = 0, MonitorWidth = 1000, MonitorHeight = 1000 };
        Assert.Equal(Primary, StripLayout.PickScreen(faraway.Monitor, Both));
    }

    [Fact]
    public void A_stored_offset_is_clamped_inside_the_working_area()
    {
        var p = new StripPlacement { Edge = StripEdge.Right, Anchor = StripAnchor.Top, OffsetDip = 5000, MonitorWidth = 1920, MonitorHeight = 1080 };
        (_, _, int y) = StripLayout.Resolve(p, Both, 34, 100);
        Assert.Equal(1040 - 100, y);
    }
}
