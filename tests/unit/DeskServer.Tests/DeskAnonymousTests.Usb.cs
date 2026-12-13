using System.Net.WebSockets;
using System.Text.Json.Nodes;
using Mat.Remote.Contracts.Desk;
using Matgate.Agent;
using Xunit;

namespace Mat.Desk.Server.Tests;

// Step 14 B: the viewer's USB devices never reach a host for a viewer without an account (either way), and a relay node passes them on with their bytes like the coordinator does.
public sealed partial class DeskAnonymousTests
{
    private static Task SendWithPayloadAsync(ClientWebSocket socket, string op, JsonObject data, byte[] payload) =>
        AgentWire.SendAsync(socket, new AgentFrame { Kind = "evt", Op = op, Data = data, Payload = payload }, CancellationToken.None);

    private static JsonObject Usb(string session, params (string Name, JsonNode? Value)[] fields)
    {
        var data = new JsonObject { ["session"] = session, ["id"] = "dev-0001" };
        foreach (var (name, value) in fields)
        {
            data[name] = value;
        }

        return data;
    }

    [Fact]
    public async Task An_anonymous_viewer_gets_no_USB_through_either_way()
    {
        var (deskId, host) = await HostAsync();
        var session = await SessionAsync(deskId);
        using var viewer = await ViewerAsync(session);
        await HandshakeAsync(host, viewer, session.Session);

        await SendAsync(viewer, DeskUsbOps.Offer, Usb(session.Session, ("busId", "1-2"), ("vid", 1), ("pid", 2), ("cls", 8), ("name", "Stick")));
        await SendWithPayloadAsync(viewer, DeskUsbOps.Data, Usb(session.Session, ("seq", 1)), new byte[100]);
        await SendAsync(viewer, "screen.input", new JsonObject { ["session"] = session.Session, ["t"] = "m", ["x"] = 1, ["y"] = 2 });
        Assert.Equal(2, (await ExpectAsync(host, "screen.input")).Data!["y"]!.GetValue<int>());

        await SendAsync(host, DeskUsbOps.State, Usb(session.Session, ("state", DeskUsbStates.Attached)));
        await SendWithPayloadAsync(host, DeskUsbOps.Data, Usb(session.Session, ("seq", 1)), new byte[100]);
        await SendAsync(host, ScreenTiles.Op, new JsonObject { ["session"] = session.Session, ["seq"] = 3 });
        Assert.Equal(3, (await ExpectAsync(viewer, ScreenTiles.Op)).Data!["seq"]!.GetValue<int>());
        Assert.DoesNotContain(_memory.Recent(10), entry => entry.Kind.StartsWith("Desk USB", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_relay_node_passes_USB_with_its_bytes_both_ways_for_a_viewer_with_an_account()
    {
        // The coordinator hands only anonymous sessions to nodes today; a ticket of a signed-in viewer is what a later one would sign - the node's relay is the coordinator's.
        var node = await StartNodeAsync();
        var signer = new DeskTicketSigner(_key);
        var session = "s" + Guid.NewGuid().ToString("N");
        DeskTicket Signed(string role) => new()
        {
            Id = Guid.NewGuid().ToString("N"),
            Session = session,
            Role = role,
            DeskId = "123456789",
            Node = NodeName,
            Expires = DateTimeOffset.UtcNow.AddMinutes(1),
            HostName = "KUNDE-PC",
            HostViewMode = true,
            Viewer = "Sue Support",
            Server = "MatDesk",
            Anonymous = false,
        };

        var address = $"ws://127.0.0.1:{node.Port}{DeskApi.RelayPath(session)}";
        var leg = Keep(new ClientWebSocket());
        leg.Options.SetRequestHeader("Authorization", "Bearer " + signer.Sign(Signed(DeskTicketRoles.Host)));
        await leg.ConnectAsync(new Uri(address), CancellationToken.None);
        await AgentWire.SendAsync(leg, Hello(AllFeatures), CancellationToken.None);
        var viewer = Keep(new ClientWebSocket());
        viewer.Options.SetRequestHeader("Authorization", "Bearer " + signer.Sign(Signed(DeskTicketRoles.Viewer)));
        await viewer.ConnectAsync(new Uri(address + "?picture=tiles&quality=auto"), CancellationToken.None);

        await SendAsync(viewer, DeskOps.Hello, new JsonObject { ["session"] = session });
        var hello = (await ExpectAsync(leg, DeskOps.Hello)).Data!;
        Assert.Equal(("Sue Support", false), (hello["viewer"]!.GetValue<string>(), hello["anonymous"]?.GetValue<bool>() ?? false));
        await SendAsync(leg, DeskOps.Accepted, new JsonObject { ["session"] = session, ["mode"] = DeskModes.Control });
        await ExpectAsync(viewer, DeskOps.Accepted);
        var open = await ExpectAsync(leg, "screen.open");
        await SendAsync(leg, "screen.open", new JsonObject { ["width"] = 1280, ["height"] = 720 }, kind: "res", id: open.Id);
        await ExpectAsync(viewer, "screen.ready");

        var up = new byte[DeskUsbLimits.MaxChunk];
        new Random(7).NextBytes(up);
        await SendAsync(viewer, DeskUsbOps.Offer, Usb(session, ("busId", "1-2"), ("vid", 1), ("pid", 2), ("cls", 8), ("name", "Stick")));
        Assert.Equal("Stick", (await ExpectAsync(leg, DeskUsbOps.Offer)).Data!["name"]!.GetValue<string>());
        await SendWithPayloadAsync(viewer, DeskUsbOps.Data, Usb(session, ("seq", 1)), up);
        Assert.Equal(up, (await ExpectAsync(leg, DeskUsbOps.Data)).Payload.ToArray());

        var down = new byte[5000];
        new Random(8).NextBytes(down);
        await SendAsync(leg, DeskUsbOps.State, Usb(session, ("state", DeskUsbStates.Attached)));
        Assert.Equal(DeskUsbStates.Attached, (await ExpectAsync(viewer, DeskUsbOps.State)).Data!["state"]!.GetValue<string>());
        await SendWithPayloadAsync(leg, DeskUsbOps.Data, Usb(session, ("seq", 1)), down);
        Assert.Equal(down, (await ExpectAsync(viewer, DeskUsbOps.Data)).Payload.ToArray());
        await SendAsync(viewer, DeskUsbOps.Ack, Usb(session, ("bytes", down.Length)));
        Assert.Equal(down.Length, (await ExpectAsync(leg, DeskUsbOps.Ack)).Data!["bytes"]!.GetValue<int>());
    }
}
