using System.Text.Json;
using Matgate.Agent.Setup;
using Matgate.Agent.Ui;
using Xunit;

namespace Matgate.Agent.Tests;

// What the icon does about the installation it belongs to (Linux and macOS), and what an update from the setup's window tells the elevated half.
public sealed class TraySetupTests
{
    [Theory]
    [InlineData(true, true, true, false)]    // as always
    [InlineData(true, false, false, true)]   // removed
    [InlineData(true, false, true, true)]    // set up again, now without the icon
    [InlineData(false, false, true, false)]  // set up without the icon, opened from the menu of the applications
    [InlineData(false, true, true, false)]   // the icon was switched on meanwhile
    [InlineData(false, false, false, true)]  // opened from the menu, then removed
    public void The_icon_ends_when_its_installation_goes(bool startedAtSignIn, bool startsAtSignIn, bool programThere, bool ends) =>
        Assert.Equal(ends, AgentTray.EndsItself(startedAtSignIn, startsAtSignIn, programThere));

    private static SetupOptions Installed() => new()
    {
        Port = 7600, Roots = [new AgentRoot { Name = "Daten", Path = "/srv/data" }], Claude = false, Shell = true, Screen = false, Tunnel = true,
        AutoUpdate = false, RunAs = "anna", MatgateUrl = "https://matgate.example.com", Version = "0.1.0.1",
    };

    // The window runs as the person and cannot read the settings: whatever it believes them to be must not reach the setup.
    [Fact]
    public void An_update_names_no_setting() =>
        Assert.Equal(["setup", "--keep-settings"], AgentInstall.SetupArguments(Installed().Unchanged()));

    [Fact]
    public void The_elevated_setup_keeps_every_setting()
    {
        var kept = Installed().Unchanged();
        Assert.Equal((7600, false, true, false, true, false, "anna"), (kept.Port, kept.Claude, kept.Shell, kept.Screen, kept.Tunnel, kept.AutoUpdate, kept.RunAs));
        Assert.Equal("/srv/data", Assert.Single(kept.Roots).Path);
        // Null is "stays as it is": the address and the logo.
        Assert.Null(kept.MatgateUrl);
        Assert.Null(kept.Logo);
        // Who asks for the permissions of a Mac is no setting: the window that updates says it, or the service asks as well.
        Assert.False(kept.WindowAsks);
        Assert.True(Installed().Unchanged(windowAsks: true).WindowAsks);
    }

    // "settings-json", read by the window: everything it shows comes across.
    [Fact]
    public void The_settings_come_across_to_the_window()
    {
        var read = JsonSerializer.Deserialize<SetupOptions>(JsonSerializer.Serialize(Installed()))!;
        Assert.Equal((7600, true, "https://matgate.example.com", "anna", "0.1.0.1"), (read.Port, read.Tunnel, read.MatgateUrl, read.RunAs, read.Version));
        Assert.Equal("Daten", Assert.Single(read.Roots).Name);
        Assert.Contains("--tunnel", AgentInstall.SetupArguments(read));
    }

    [Fact]
    public void An_older_version_is_an_update_and_an_unknown_one_is_not()
    {
        Assert.True(AgentSetup.IsUpdate(new SetupOptions { Version = "0.0.0.1" }));
        Assert.False(AgentSetup.IsUpdate(new SetupOptions { Version = AgentVersion.Number }));
        Assert.False(AgentSetup.IsUpdate(new SetupOptions { Version = "" }));
    }
}
