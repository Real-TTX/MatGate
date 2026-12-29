using MatDesktop;
using Matgate.Agent.Ui;
using Xunit;

namespace Matgate.Agent.Tests;

// A Mac whose screen is set up but not allowed yet: the icon says so and offers the window for it.
public sealed class TrayPermissionTests
{
    [Fact]
    public void The_menu_names_what_is_missing()
    {
        Assert.Equal("Bildschirm freigeben …", AgentTray.PermissionItem((false, false)));
        Assert.Equal("Bildschirm freigeben …", AgentTray.PermissionItem((false, true)));
        Assert.Equal("Maus und Tastatur freigeben …", AgentTray.PermissionItem((true, false)));
    }

    // Null is every other system, a Mac without the screen, and one that has not answered yet.
    [Fact]
    public void Without_anything_missing_nothing_changes()
    {
        foreach (var allowed in new (bool, bool)?[] { (true, true), null })
        {
            Assert.Null(AgentTray.PermissionItem(allowed));
            Assert.Equal((MatState.Running, "bereit"), AgentTray.WithPermissions(MatState.Running, "bereit", allowed));
        }
    }

    [Fact]
    public void A_running_agent_needs_attention_and_says_where_to_go()
    {
        var (state, detail) = AgentTray.WithPermissions(MatState.Running, "bereit", (true, false));
        Assert.Equal(("Freigabe fehlt", "--mat-warning"), (state.Word, state.ColorToken));
        Assert.Contains(AgentTray.PermissionItem((true, false))!, detail);
    }

    // An agent that stands still, or whose screen somebody looks at, has more to say.
    [Fact]
    public void Other_states_stay()
    {
        foreach (var state in new[] { MatState.Stopped, MatState.Waiting, MatState.NotSetUp, MatState.Custom("Bildschirm wird angesehen", "--mat-accent", MatStateMark.Dot) })
        {
            Assert.Equal((state, "x"), AgentTray.WithPermissions(state, "x", (false, false)));
        }
    }
}
