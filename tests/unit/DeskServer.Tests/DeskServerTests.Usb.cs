using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text.Json.Nodes;
using Mat.Remote.Contracts.Desk;
using Matgate.Agent;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Mat.Desk.Server.Tests;

// Step 14 B (docs/thixdesk-plan.md): the viewer's USB devices travel as screen.usb.* events of the session. The server passes them on in "control" (with their bytes), drops what a
// watching viewer sends, drops everything while the administrator's "USB-Weiterleitung" is off, and journals attached/detached - never the bytes.
public sealed partial class DeskServerTests
{
    private const string UsbId = "dev-0001";

    private static Task SendWithPayloadAsync(ClientWebSocket socket, string op, JsonObject data, byte[] payload) =>
        AgentWire.SendAsync(socket, new AgentFrame { Kind = "evt", Op = op, Data = data, Payload = payload }, CancellationToken.None);

    private static JsonObject Usb(params (string Name, JsonNode? Value)[] fields)
    {
        var data = new JsonObject { ["session"] = Session, ["id"] = UsbId };
        foreach (var (name, value) in fields)
        {
            data[name] = value;
        }

        return data;
    }

    private static byte[] Bytes(int length, int seed)
    {
        var bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    private async Task<(ClientWebSocket Host, ClientWebSocket Viewer, string DeskId)> OpenControlledAsync()
    {
        var (host, viewer, deskId) = await OpenWatchingAsync(DeskModes.Control, hostSays: DeskModes.Control);
        await ExpectAsync(viewer, DeskOps.Accepted);
        await ExpectAsync(viewer, DeskOps.Mode);
        await OpenScreenAsync(host, viewer);
        return (host, viewer, deskId);
    }

    [Fact]
    public async Task USB_events_pass_both_ways_in_control_with_their_bytes_and_attach_and_detach_are_journaled_without_them()
    {
        var (host, viewer, deskId) = await OpenControlledAsync();
        using var _1 = host;
        using var _2 = viewer;

        await SendAsync(viewer, DeskUsbOps.Offer, Usb(("busId", "1-2"), ("vid", 0x0529), ("pid", 0x0001), ("cls", 255), ("name", "Lizenz-Dongle")));
        var offer = (await ExpectAsync(host, DeskUsbOps.Offer)).Data!;
        Assert.Equal((Session, UsbId, "Lizenz-Dongle"), (offer["session"]!.GetValue<string>(), offer["id"]!.GetValue<string>(), offer["name"]!.GetValue<string>()));

        // A full chunk of USB/IP bytes from the viewer reaches the host as it was sent.
        var up = Bytes(DeskUsbLimits.MaxChunk, 1);
        await SendWithPayloadAsync(viewer, DeskUsbOps.Data, Usb(("seq", 1)), up);
        var data = await ExpectAsync(host, DeskUsbOps.Data);
        Assert.Equal(up, data.Payload.ToArray());

        await SendAsync(host, DeskUsbOps.State, Usb(("state", DeskUsbStates.Attached)));
        Assert.Equal(DeskUsbStates.Attached, (await ExpectAsync(viewer, DeskUsbOps.State)).Data!["state"]!.GetValue<string>());

        var down = Bytes(1000, 2);
        await SendWithPayloadAsync(host, DeskUsbOps.Data, Usb(("seq", 1)), down);
        Assert.Equal(down, (await ExpectAsync(viewer, DeskUsbOps.Data)).Payload.ToArray());
        await SendAsync(host, DeskUsbOps.Ack, Usb(("bytes", up.Length)));
        Assert.Equal(up.Length, (await ExpectAsync(viewer, DeskUsbOps.Ack)).Data!["bytes"]!.GetValue<int>());
        await SendAsync(viewer, DeskUsbOps.Ack, Usb(("bytes", down.Length)));
        Assert.Equal(down.Length, (await ExpectAsync(host, DeskUsbOps.Ack)).Data!["bytes"]!.GetValue<int>());

        // A chunk over the limit is dropped; the session goes on.
        await SendWithPayloadAsync(viewer, DeskUsbOps.Data, Usb(("seq", 2)), new byte[DeskUsbLimits.MaxChunk + 1]);
        await SendAsync(viewer, "screen.ack", new JsonObject { ["seq"] = 9 });
        Assert.Equal(9, (await ExpectAsync(host, "screen.ack")).Data!["seq"]!.GetValue<int>());

        await SendAsync(viewer, DeskUsbOps.Detach, Usb(("reason", DeskUsbReasons.Viewer)));
        await ExpectAsync(host, DeskUsbOps.Detach);
        await SendAsync(host, DeskUsbOps.State, Usb(("state", DeskUsbStates.Detached), ("reason", DeskUsbReasons.Viewer)));
        await ExpectAsync(viewer, DeskUsbOps.State);

        var log = await EventuallyAsync(() => Task.FromResult(_memory.Recent(10)), entries => entries.Count(entry => entry.Kind.StartsWith("Desk USB", StringComparison.Ordinal)) == 2);
        var attached = Assert.Single(log, entry => entry.Kind == "Desk USB attached");
        var detached = Assert.Single(log, entry => entry.Kind == "Desk USB detached");
        Assert.Equal(("sue", deskId, "KUNDE-PC", "quick", "Lizenz-Dongle 0529:0001 #dev-0001"), (attached.UserName, attached.DeskId, attached.HostName, attached.HostKind, attached.Origin));
        Assert.Equal((DeskUsbReasons.Viewer, $"Lizenz-Dongle 0529:0001 #dev-0001, {up.Length + down.Length} bytes"), (detached.EndReason, detached.Origin));
        Assert.True(detached.Started <= detached.Ended);
    }

    [Fact]
    public async Task A_device_still_attached_when_the_session_ends_is_journaled_as_ended()
    {
        var (host, viewer, _) = await OpenControlledAsync();
        using var _1 = host;
        await SendAsync(viewer, DeskUsbOps.Offer, Usb(("busId", "1-2"), ("vid", 1), ("pid", 2), ("cls", 8), ("name", "Stick")));
        await ExpectAsync(host, DeskUsbOps.Offer);
        await SendAsync(host, DeskUsbOps.State, Usb(("state", DeskUsbStates.Attached)));
        await ExpectAsync(viewer, DeskUsbOps.State);

        await viewer.CloseAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None);
        viewer.Dispose();

        var log = await EventuallyAsync(() => Task.FromResult(_memory.Recent(10)), entries => entries.Any(entry => entry.Kind == "Desk USB detached"));
        Assert.Equal(DeskUsbReasons.Ended, Assert.Single(log, entry => entry.Kind == "Desk USB detached").EndReason);
    }

    [Fact]
    public async Task A_watching_viewer_cannot_offer_or_send_USB_but_hears_the_hosts_state()
    {
        var (host, viewer, _) = await OpenWatchingAsync();
        using var _1 = host;
        using var _2 = viewer;
        await ExpectAsync(viewer, DeskOps.Accepted);
        await ExpectAsync(viewer, DeskOps.Mode);
        await OpenScreenAsync(host, viewer);

        await SendAsync(viewer, DeskUsbOps.Offer, Usb(("busId", "1-2"), ("vid", 1), ("pid", 2), ("cls", 8), ("name", "Stick")));
        await SendWithPayloadAsync(viewer, DeskUsbOps.Data, Usb(("seq", 1)), Bytes(100, 3));
        await SendAsync(viewer, DeskUsbOps.Ack, Usb(("bytes", 1)));
        await SendAsync(viewer, DeskUsbOps.Detach, Usb(("reason", DeskUsbReasons.Viewer)));
        await SendAsync(viewer, "screen.ack", new JsonObject { ["seq"] = 4 });
        Assert.Equal(4, (await ExpectAsync(host, "screen.ack")).Data!["seq"]!.GetValue<int>());

        // The host says why: the viewer is told.
        await SendAsync(host, DeskUsbOps.State, Usb(("state", DeskUsbStates.Blocked), ("reason", DeskUsbReasons.ViewOnly)));
        Assert.Equal(DeskUsbReasons.ViewOnly, (await ExpectAsync(viewer, DeskUsbOps.State)).Data!["reason"]!.GetValue<string>());
    }

    [Fact]
    public async Task With_USB_forwarding_switched_off_the_feature_is_gone_and_the_server_drops_USB_both_ways()
    {
        Assert.Contains(DeskApi.FeatureUsb, (await _http.GetFromJsonAsync<DeskInfo>(DeskApi.InfoPath, DeskApi.Json))!.Features);
        var settings = _app.Services.GetRequiredService<DeskSettingsStore>();
        settings.Save(new DeskSettings { Usb = false });
        Assert.DoesNotContain(DeskApi.FeatureUsb, (await _http.GetFromJsonAsync<DeskInfo>(DeskApi.InfoPath, DeskApi.Json))!.Features);
        Assert.False(_memory.Settings.Usb);
        // The old way of saving keeps it.
        settings.Save(DeskApi.QuickOn, "Support");
        Assert.False(settings.Current.Usb);

        var (host, viewer, _) = await OpenControlledAsync();
        using var _1 = host;
        using var _2 = viewer;
        await SendAsync(viewer, DeskUsbOps.Offer, Usb(("busId", "1-2"), ("vid", 1), ("pid", 2), ("cls", 8), ("name", "Stick")));
        await SendWithPayloadAsync(viewer, DeskUsbOps.Data, Usb(("seq", 1)), Bytes(100, 4));
        await SendAsync(viewer, "screen.ack", new JsonObject { ["seq"] = 5 });
        Assert.Equal(5, (await ExpectAsync(host, "screen.ack")).Data!["seq"]!.GetValue<int>());
        await SendAsync(host, DeskUsbOps.State, Usb(("state", DeskUsbStates.Attached)));
        await SendWithPayloadAsync(host, DeskUsbOps.Data, Usb(("seq", 1)), Bytes(100, 5));
        await SendAsync(host, ScreenTiles.Op, new JsonObject { ["session"] = Session, ["seq"] = 6 });
        Assert.Equal(6, (await ExpectAsync(viewer, ScreenTiles.Op)).Data!["seq"]!.GetValue<int>());
        Assert.DoesNotContain(_memory.Recent(10), entry => entry.Kind.StartsWith("Desk USB", StringComparison.Ordinal));

        // Switched on again it counts at once, in the running session.
        settings.Save(new DeskSettings());
        await SendAsync(viewer, DeskUsbOps.Offer, Usb(("busId", "1-2"), ("vid", 1), ("pid", 2), ("cls", 8), ("name", "Stick")));
        await ExpectAsync(host, DeskUsbOps.Offer);
    }

    [Theory]
    [InlineData(DeskUsbOps.Offer)]
    [InlineData(DeskUsbOps.Data)]
    [InlineData(DeskUsbOps.Ack)]
    [InlineData(DeskUsbOps.Detach)]
    public void A_viewer_may_send_USB_events_in_control_only(string op)
    {
        Assert.True(ScreenOps.Allowed(op, watchOnly: false));
        Assert.False(ScreenOps.Allowed(op, watchOnly: true));
        Assert.True(ScreenOps.UsbAllowed(op, anonymous: false, usbOn: true));
        Assert.False(ScreenOps.UsbAllowed(op, anonymous: true, usbOn: true));
        Assert.False(ScreenOps.UsbAllowed(op, anonymous: false, usbOn: false));
    }

    [Fact]
    public void The_state_is_the_hosts_word_and_only_a_USB_data_frame_carries_a_chunk()
    {
        Assert.False(ScreenOps.Allowed(DeskUsbOps.State, watchOnly: false));
        Assert.True(ScreenOps.UsbAllowed("screen.input", anonymous: true, usbOn: false));
        Assert.True(ScreenOps.SizeAllowed(new AgentFrame { Kind = "evt", Op = DeskUsbOps.Data, Data = new JsonObject { ["id"] = UsbId }, Payload = new byte[DeskUsbLimits.MaxChunk] }));
        Assert.False(ScreenOps.SizeAllowed(new AgentFrame { Kind = "evt", Op = DeskUsbOps.Data, Payload = new byte[DeskUsbLimits.MaxChunk + 1] }));
        Assert.False(ScreenOps.SizeAllowed(new AgentFrame { Kind = "evt", Op = DeskUsbOps.Data, Data = new JsonObject { ["x"] = new string('<', 20_000) } }));
        Assert.False(ScreenOps.SizeAllowed(new AgentFrame { Kind = "evt", Op = DeskUsbOps.Offer, Payload = new byte[ScreenOps.SmallFrameBytes + 1] }));
    }

    [Theory]
    [InlineData(DeskUsbStates.Blocked, DeskUsbReasons.Class, DeskUsbReasons.Class)]
    [InlineData(DeskUsbStates.Denied, null, DeskUsbStates.Denied)]
    [InlineData(DeskUsbStates.Detached, DeskUsbReasons.Customer, DeskUsbReasons.Customer)]
    public void A_device_that_ends_after_it_was_attached_is_journaled_with_its_own_reason_and_time(string state, string? reason, string written)
    {
        var lines = new List<DeskLogEntry>();
        var journal = new DeskUsbJournal(() => new DeskLogEntry(), lines.Add);
        AgentFrame Frame(string op, JsonObject data, byte[]? payload = null)
        {
            data["session"] = Session;
            data["id"] = UsbId;
            return new AgentFrame { Kind = "evt", Op = op, Data = data, Payload = payload ?? [] };
        }

        journal.FromViewer(Frame(DeskUsbOps.Offer, new JsonObject { ["name"] = "Stick", ["vid"] = 1, ["pid"] = 2 }));
        journal.FromHost(Frame(DeskUsbOps.State, new JsonObject { ["state"] = DeskUsbStates.Attached }));
        journal.FromViewer(Frame(DeskUsbOps.Data, new JsonObject { ["seq"] = 0 }, new byte[100]));

        journal.FromHost(Frame(DeskUsbOps.State, new JsonObject { ["state"] = state, ["reason"] = reason }));
        journal.SessionEnded();

        Assert.Equal(["Desk USB attached", "Desk USB detached"], lines.Select(line => line.Kind));
        Assert.Equal((written, "Stick 0001:0002 #dev-0001, 100 bytes"), (lines[1].EndReason, lines[1].Origin));
        // The time it was attached, not the session's.
        Assert.InRange(lines[1].Started, lines[0].Started.AddSeconds(-1), lines[0].Started);
    }
}
