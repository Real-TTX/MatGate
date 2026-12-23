using Matgate.Models;
using Xunit;

namespace Matgate.Access.Tests;

// What stands on Home and in what order - also for everybody whose order was stored before there was a Home.
public sealed class HomeLayoutTests
{
    [Fact]
    public void Whoever_arranged_nothing_has_Home_as_it_comes()
    {
        Assert.Equal(HomeLayout.Keys, HomeLayout.Order(null));
        Assert.Equal(HomeLayout.Keys, HomeLayout.Order([]));
        Assert.Equal(["places", "workspaces"], HomeLayout.Hidden([], []).Order());
    }

    [Fact]
    public void An_arrangement_of_Home_stays_as_it_was_chosen()
    {
        string[] order = ["workspaces", "search", "quick", "open", "favorites", "recent", "places", "farm"];

        Assert.Equal(order, HomeLayout.Order(order));
        Assert.Equal(["quick"], HomeLayout.Hidden(order, ["quick"]));
        Assert.Empty(HomeLayout.Hidden(order, []));
    }

    [Fact]
    public void The_built_in_order_of_the_old_start_page_was_no_choice()
    {
        string[] before = ["search", "quick", "folders", "recent", "connections", "places", "workspaces", "farm"];

        Assert.Equal(HomeLayout.Keys, HomeLayout.Order(before));
        Assert.Equal(["farm", "places", "workspaces"], HomeLayout.Hidden(before, ["farm", "folders"]).Order());
    }

    [Fact]
    public void An_order_chosen_on_the_old_start_page_is_kept_with_the_open_sessions_above_the_lists()
    {
        string[] before = ["quick", "recent", "search", "folders", "connections", "farm", "places", "workspaces"];

        Assert.Equal(["quick", "open", "recent", "search", "favorites", "farm", "places", "workspaces"], HomeLayout.Order(before));
    }
}
