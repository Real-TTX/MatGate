using System.Net.Sockets;
using Matgate.Agent.Setup;
using Xunit;

namespace Matgate.Agent.Tests.Unix;

// Not compiled on Windows, as Matgate.Agent's own Unix folder is not. The icon in a real desktop, the service and its restart: tests/agent-tray-linux.js.
public sealed class LinuxDesktopTests
{
    [Fact]
    public void The_menu_entry_opens_info_and_offers_the_restart()
    {
        var entry = LinuxDesktop.MenuEntry();
        Assert.StartsWith("[Desktop Entry]\n", entry);
        Assert.Contains($"\nExec={UnixInstaller.InstalledProgram} tray --info\n", entry);
        Assert.Contains("\nActions=restart;\n", entry);
        Assert.Contains("\n[Desktop Action restart]\n", entry);
        Assert.Contains($"\nExec={UnixInstaller.InstalledProgram} tray --restart\n", entry);
        Assert.EndsWith("--restart\n", entry);
        // A carriage return would become part of a value, wherever the program was built.
        Assert.DoesNotContain('\r', entry + LinuxDesktop.AutostartEntry());
    }

    [Fact]
    public void The_autostart_entry_starts_the_icon_without_a_window() =>
        Assert.Contains($"\nExec={UnixInstaller.InstalledProgram} tray\n", LinuxDesktop.AutostartEntry());

    [Fact]
    public void The_menu_entry_has_its_picture_in_the_program()
    {
        using var picture = typeof(LinuxDesktop).Assembly.GetManifestResourceStream("matgate-agent.png");
        Assert.NotNull(picture);
        Assert.Equal(0x89, picture.ReadByte());
    }

    // An agent that starts makes its socket and opens it to everybody a moment later. (Root may always, so it proves nothing there.)
    [Fact]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void An_agent_that_nobody_may_ask_yet_counts_as_silent()
    {
        const int port = 47488;
        File.Delete(AgentStatus.PipeName(port));
        using var agent = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        agent.Bind(new UnixDomainSocketEndPoint(AgentStatus.PipeName(port)));
        agent.Listen();
        File.SetUnixFileMode(AgentStatus.PipeName(port), UnixFileMode.None);
        try
        {
            Assert.Null(AgentStatus.Query(port));
        }
        finally
        {
            File.Delete(AgentStatus.PipeName(port));
        }
    }

    // loginctl's list: the sign-in screen (class greeter) and root get no icon, somebody with two sessions gets one.
    [Fact]
    public void Only_people_get_an_icon()
    {
        const string sessions = "   c1  120 gdm   seat0 tty1\n    2 1000 anna  seat0 tty2\n    3 1000 anna  -     pts/0\n    4    0 root  -     pts/1\n    5 1001 berta -     -\n\n";
        Assert.Equal([1000u, 1001u], LinuxDesktop.People(sessions, session => session == "c1" ? "greeter\n" : "user\n"));
        Assert.Empty(LinuxDesktop.People("", _ => "user"));
    }

    [Theory]
    [InlineData("PATH=/usr/bin\nDISPLAY=:0\nLANG=de_DE.UTF-8\n", true)]
    [InlineData("PATH=/usr/bin\nWAYLAND_DISPLAY=wayland-0\n", false)]
    [InlineData("DISPLAY=\n", false)]
    [InlineData("", false)]
    public void An_icon_needs_a_display(string environment, bool has) => Assert.Equal(has, LinuxDesktop.HasDisplay(environment));

    // Only somebody who closed the question themselves is not told how it goes in a terminal.
    [Theory]
    [InlineData("Failed to restart matgate-agent.service: Access denied\n", 6, nameof(Asked.Declined))]
    [InlineData("Failed to restart matgate-agent.service: Access denied\n", 0, nameof(Asked.NotPossible))]
    [InlineData("Failed to restart matgate-agent.service: Interactive authentication required.\n", 6, nameof(Asked.NotPossible))]
    [InlineData("Job for matgate-agent.service failed because the control process exited with error code.\n", 6, nameof(Asked.NotPossible))]
    public void A_refusal_is_said_unless_somebody_said_no(string said, int seconds, string asked) =>
        Assert.Equal(asked, LinuxDesktop.Refusal(said, TimeSpan.FromSeconds(seconds)).ToString());

    [Theory]
    [InlineData(":0", ":0")]
    [InlineData(":0.0", ":0")]
    [InlineData("localhost:10.0", "localhost:10")]
    [InlineData("10.0.0.5:1", "10.0.0.5:1")]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void A_screen_has_one_name(string? display, string? screen) => Assert.Equal(OperatingSystem.IsLinux() ? screen : null, TrayPlace.Screen(display));

    [Theory]
    [InlineData("", "root")]
    [InlineData("anna", "anna")]
    public void The_window_names_who_the_programs_run_as(string shown, string said)
    {
        var arguments = AgentInstall.SetupArguments(new SetupOptions { RunAs = shown });
        Assert.Equal(said, arguments[arguments.IndexOf("--user") + 1]);
    }

    [Fact]
    public void The_second_icon_of_a_person_finds_the_place_taken_until_the_first_one_ends()
    {
        var folder = Directory.CreateTempSubdirectory("matgate-agent-test-").FullName;
        try
        {
            Assert.True(TrayPlace.Take(folder, ":0", out var first));
            Assert.NotNull(first);
            Assert.False(TrayPlace.Take(folder, ":0", out var second));
            Assert.Null(second);
            // Signed in at a second desktop: that one has its own.
            Assert.True(TrayPlace.Take(folder, ":10", out var other));
            other!.Dispose();
            first.Dispose();
            Assert.True(TrayPlace.Take(folder, ":0", out var third));
            third!.Dispose();
            // No folder to lock in: the icon comes up all the same.
            Assert.True(TrayPlace.Take(Path.Combine(folder, "gone"), ":0", out var none));
            Assert.Null(none);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
