using MatDesktop;
using Matgate.Agent.Ui;
using Xunit;

namespace Matgate.Agent.Tests;

// The icon starts again from the program file once an update has replaced it - but not while the display of a Mac sleeps: the new process could not come up then.
public sealed class TrayRestartTests : IDisposable
{
    private static readonly (DateTime, long) Before = (new DateTime(2026, 12, 24, 1, 0, 0, DateTimeKind.Utc), 60_000_000);
    private static readonly (DateTime, long) After = (new DateTime(2026, 12, 24, 3, 0, 0, DateTimeKind.Utc), 60_000_512);

    private readonly Func<bool> _probe = MatDisplay.Probe;

    public void Dispose() => MatDisplay.Probe = _probe;

    [Fact]
    public void An_update_restarts_the_icon()
    {
        MatDisplay.Probe = () => true;
        Assert.True(AgentTray.StartsAgain(Before, After));
        // a build of the same size, and one of the same minute
        Assert.True(AgentTray.StartsAgain(Before, (After.Item1, Before.Item2)));
        Assert.True(AgentTray.StartsAgain(Before, (Before.Item1, After.Item2)));
    }

    [Fact]
    public void While_the_display_sleeps_the_icon_that_runs_stays_and_the_restart_comes_afterwards()
    {
        var isOn = false;
        MatDisplay.Probe = () => isOn;
        Assert.False(AgentTray.StartsAgain(Before, After));
        Assert.False(AgentTray.StartsAgain(Before, After));

        isOn = true;
        Assert.True(AgentTray.StartsAgain(Before, After));
    }

    // Asked every four seconds for as long as the icon runs: the display only matters once there is an update.
    [Fact]
    public void Without_an_update_the_display_is_not_asked()
    {
        MatDisplay.Probe = () => throw new InvalidOperationException("not to be asked");
        Assert.False(AgentTray.StartsAgain(Before, Before));
    }

    // A file that cannot be read right now (the moment it is replaced) is no update.
    [Fact]
    public void A_file_that_cannot_be_read_is_no_update()
    {
        MatDisplay.Probe = () => true;
        Assert.False(AgentTray.StartsAgain(Before, default));
        Assert.False(AgentTray.StartsAgain(default, After));
    }
}
