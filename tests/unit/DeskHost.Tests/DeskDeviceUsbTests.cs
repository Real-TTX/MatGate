using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Mat.Remote.Contracts.Desk;
using Matgate.Agent;
using Matgate.Agent.Desk;
using Xunit;

namespace Matgate.DeskHost.Tests;

// Step 14 B on an installed device (no handshake, nobody to ask: AgentConfig.UsbAllowed is the answer) and the pinned usbip-win2.
public sealed class DeskDeviceUsbTests
{
    private const string Session = "device-session-1";

    private readonly FrameLog _toViewer = new();
    private readonly DeskDeviceUsbPlugin _plugin;
    private readonly DeskUsb _usb;
    private int _asked;

    public DeskDeviceUsbTests()
    {
        _usb = new DeskUsb(new NeverAttaches(), (_, _) =>
        {
            Interlocked.Increment(ref _asked);
            return Task.FromResult(false);
        });
        _plugin = new DeskDeviceUsbPlugin(new FakeScreenPlugin(), _usb);
    }

    private Task OpenAsync(bool viewOnly) => _plugin.AnswerAsync(
        new AgentFrame { Id = 1, Kind = "req", Op = "screen.open", Data = new JsonObject { ["session"] = Session, ["viewer"] = "Anna Meier", ["viewOnly"] = viewOnly } },
        _toViewer.SendAsync,
        CancellationToken.None);

    private Task OfferAsync(string id) => _plugin.EventAsync(new AgentFrame
    {
        Kind = "evt",
        Op = DeskUsbOps.Offer,
        Data = new JsonObject { ["session"] = Session, ["id"] = id, ["busId"] = "1-2", ["vid"] = 1, ["pid"] = 2, ["class"] = 8, ["name"] = "Stick" },
    }, _toViewer.SendAsync);

    [Fact]
    public void The_device_says_usb_in_its_hello()
    {
        var hello = new JsonObject();
        _plugin.Describe(new JsonArray(), hello);

        Assert.Contains(DeskApi.HostFeatureUsb, ((JsonArray)hello["deskFeatures"]!).Select(node => node!.GetValue<string>()));
    }

    [Fact]
    public async Task A_watching_session_is_refused_and_one_in_control_is_asked_by_the_setting()
    {
        await OpenAsync(viewOnly: true);
        await OfferAsync("dev-0001-abcd");
        Assert.Equal((DeskUsbStates.Blocked, DeskUsbReasons.ViewOnly), State(await _toViewer.NextAsync(DeskUsbOps.State)));

        await _plugin.EventAsync(new AgentFrame { Kind = "evt", Op = ViewOnly.ModeEvent, Data = new JsonObject { ["session"] = Session, ["viewOnly"] = false } }, _toViewer.SendAsync);
        await OfferAsync("dev-0002-abcd");

        Assert.Equal(DeskUsbStates.Asked, (await _toViewer.NextAsync(DeskUsbOps.State)).Text("state"));
        Assert.Equal(DeskUsbStates.Denied, (await _toViewer.NextAsync(DeskUsbOps.State)).Text("state"));
        Assert.Equal(1, _asked);
    }

    [Fact]
    public async Task An_offer_of_a_session_that_is_not_open_on_this_connection_is_dropped()
    {
        await OfferAsync("dev-0001-abcd");

        await Task.Delay(100);
        Assert.Equal(0, _toViewer.Count(DeskUsbOps.State));
    }

    [Fact]
    public void The_usbip_win2_installers_and_command_lines_are_pinned()
    {
        Assert.Equal("0.9.8.1", UsbipWin2.Version);
        var x64 = UsbipWin2.For(Architecture.X64)!;
        Assert.Equal(("USBip-0.9.8.1-x64.exe", 26083632L, "38cad6d4432b52d5bb9409d9ad03b72fdffc4ada4cd3a48fbeca1a2752a8518a"), (x64.FileName, x64.Bytes, x64.Sha256));
        Assert.Equal(19060408L, UsbipWin2.For(Architecture.Arm64)!.Bytes);
        Assert.Null(UsbipWin2.For(Architecture.X86));

        Assert.Equal(["--tcp-port", "50123", "attach", "--remote", "127.0.0.1", "--bus-id", "1-2", "--once", "--terse"], UsbipWin2.AttachArguments(50123, "1-2"));
        Assert.Equal(["detach", "--port", "3"], UsbipWin2.DetachArguments(3));
        Assert.Equal(["--tcp-port", "50123", "attach", "--remote", "127.0.0.1", "--bus-id", "1-2", "--stop"], UsbipWin2.StopArguments(50123, "1-2"));
        Assert.Contains("/VERYSILENT", UsbipWin2.SilentArguments);
        Assert.Contains("/NORESTART", UsbipWin2.SilentArguments);
    }

    [Fact]
    public void A_file_is_only_taken_as_it_was_pinned()
    {
        var path = Path.Combine(Path.GetTempPath(), "matgate-verified-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(path, "abc");
        try
        {
            Assert.Null(VerifiedFile.Open(path, 3, new string('0', 64)));
            Assert.Null(VerifiedFile.Open(path, 4, "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"));
            using var verified = VerifiedFile.Open(path, 3, "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad");
            Assert.NotNull(verified);
            // Held open: it cannot be changed while it is used.
            Assert.Throws<IOException>(() => File.WriteAllText(path, "evil"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static (string?, string?) State(AgentFrame frame) => (frame.Text("state"), frame.Text("reason"));

    private sealed class NeverAttaches : IUsbAttacher
    {
        public bool Platform => true;

        public bool Available => true;

        public bool CanInstall => false;

        public Task<bool> InstallAsync(CancellationToken cancellationToken) => Task.FromResult(false);

        public Task<int> AttachAsync(int tcpPort, string busId, CancellationToken cancellationToken) => throw new UsbAttachException("not in this test");

        public Task DetachAsync(int? port, int tcpPort, string busId) => Task.CompletedTask;
    }
}
