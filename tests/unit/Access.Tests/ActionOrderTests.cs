using Matgate.Models;
using Xunit;

namespace Matgate.Access.Tests;

// The order of a session's buttons (SessionPreferences.OwnActionOrder): the settings page sends its whole list with every
// save, so an order counts as the user's own only when it is not a built-in one.
public class ActionOrderTests
{
    [Fact]
    public void ABuiltInOrderIsNoneOfTheUsers()
    {
        Assert.Empty(SessionPreferences.OwnActionOrder(null));
        Assert.Empty(SessionPreferences.OwnActionOrder([]));
        Assert.Empty(SessionPreferences.OwnActionOrder(SessionPreferences.SortableActions));
        // saved before an action was added
        Assert.Empty(SessionPreferences.OwnActionOrder(SessionPreferences.SortableActions.Where(key => key != "fileArea")));
        // saved while the keyboards still stood behind the window's buttons
        Assert.Empty(SessionPreferences.OwnActionOrder(["fullscreen", "popOut", "reattach", "pointer", "rightClick", "keyboard", "osk",
            "resolution", "autoResize", "zoomOut", "zoomIn", "copyUrl", "clipboard", "cad", "upload"]));
    }

    [Fact]
    public void AnythingMovedIsTheUsersOrder()
    {
        var moved = SessionPreferences.SortableActions.Where(key => key != "clipboard").Prepend("clipboard").ToList();
        Assert.Equal(moved, SessionPreferences.OwnActionOrder(moved));
        Assert.Equal(moved, SessionPreferences.OwnActionOrder(moved.Append("clipboard").Append("made-up")));
    }
}
