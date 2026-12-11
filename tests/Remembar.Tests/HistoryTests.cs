using Remembar.Navigation;

namespace Remembar.Tests;

public sealed class HistoryTests
{
    private static bool All(string _) => true;

    private static History<string> Visited(params string[] places)
    {
        var h = new History<string>();
        foreach (string p in places) h.Visit(p);
        return h;
    }

    [Fact]
    public void Back_and_forward_walk_the_trail()
    {
        var h = Visited("tasks", "task:a", "kanban");
        Assert.Equal("task:a", h.Back(All));
        Assert.Equal("tasks", h.Back(All));
        Assert.False(h.CanGoBack(All));
        Assert.Null(h.Back(All));
        Assert.Equal("tasks", h.Current);
        Assert.Equal("task:a", h.Forward(All));
        Assert.Equal("kanban", h.Forward(All));
        Assert.False(h.CanGoForward(All));
    }

    [Fact]
    public void Visiting_somewhere_new_drops_the_forward_trail()
    {
        var h = Visited("tasks", "task:a", "kanban");
        h.Back(All);
        h.Visit("settings");
        Assert.False(h.CanGoForward(All));
        Assert.Equal("task:a", h.Back(All));
    }

    [Fact]
    public void Revisiting_where_you_are_adds_nothing()
    {
        var h = Visited("tasks", "tasks", "tasks");
        Assert.False(h.CanGoBack(All));
    }

    [Fact]
    public void Places_that_no_longer_exist_are_skipped_and_dropped()
    {
        var h = Visited("tasks", "task:gone", "kanban");
        bool exists(string p) => p != "task:gone";
        Assert.Equal("tasks", h.Back(exists));
        Assert.Equal("kanban", h.Forward(exists)); // the gone one was dropped, not just skipped
        Assert.False(h.CanGoForward(All));
    }

    [Fact]
    public void Nowhere_to_go_back_to_moves_nothing()
    {
        var h = Visited("tasks", "task:gone");
        Assert.False(h.CanGoBack(p => p != "tasks"));
        Assert.Null(h.Back(p => p != "tasks"));
        Assert.Equal("task:gone", h.Current);
    }

    [Fact]
    public void Replace_swaps_a_place_everywhere()
    {
        var h = Visited("tasks", "draft", "kanban");
        h.Replace("draft", "task:new");
        Assert.Equal("task:new", h.Back(All));
    }

    [Fact]
    public void The_trail_is_capped()
    {
        var h = new History<int>(capacity: 3);
        for (int i = 0; i < 10; i++) h.Visit(i);
        Assert.Equal(8, h.Back(_ => true));
        Assert.Equal(7, h.Back(_ => true));
        Assert.Equal(6, h.Back(_ => true));
        Assert.False(h.CanGoBack(_ => true));
    }
}
