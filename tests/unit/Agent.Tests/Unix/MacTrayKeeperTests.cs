using Xunit;

namespace Matgate.Agent.Tests.Unix;

// When the service starts the icon in a Mac's menu bar once more. What launchctl says is from macOS 27, shortened.
public sealed class MacTrayKeeperTests
{
    private static string Job(string state, string end) =>
        "gui/501/com.matgate.agent.tray = {\n\tactive count = 0\n\tstate = " + state + "\n\truns = 2\n" + end + "\tresource coalition = {\n\t\tstate = active\n\t}\n}\n";

    [Fact]
    public void An_icon_macOS_refused_is_started_again() =>
        Assert.True(MacTrayKeeper.WasRefused(Job("not running", "\tlast exit reason = OS_REASON_CODESIGNING\n\tjob state = spawn failed\n")));

    // launchd still names the last reason while the icon runs again.
    [Fact]
    public void An_icon_that_runs_is_left_alone() =>
        Assert.False(MacTrayKeeper.WasRefused(Job("running", "\tpid = 67336\n\tlast exit reason = OS_REASON_CODESIGNING\n\tjob state = running\n")));

    [Theory]
    [InlineData("\tlast exit code = 0\n\tjob state = exited\n")]
    [InlineData("\tlast exit code = (never exited)\n")]
    [InlineData("\tlast terminating signal = Terminated: 15\n")]
    public void An_icon_that_ended_otherwise_stays_closed(string end) =>
        Assert.False(MacTrayKeeper.WasRefused(Job("not running", end)));
}
