using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Mat.Desk.Server;
using Mat.Remote.Contracts.Desk;
using Matgate.Agent;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Matgate.Desk.Tests;

// Step 17 B (docs/thixdesk-plan.md): QuickDesk for iOS hands its connection over from the app (asked, no picture) to its broadcast extension (the picture). When both sockets say
// "handover", the accepted session moves to the new socket: the new host is told desk.handover with what the viewer's screen.open asked, the viewer's words go there, its pictures
// reach the viewer, and the old socket's end ends nothing. Without "handover" a new socket ends the session as before.
public sealed partial class DeskEndpointTests
{
    [Fact]
    public async Task An_accepted_session_moves_with_a_host_that_hands_over_and_the_viewer_notices_nothing()
    {
        var (quick, app, viewer, session) = await PhoneSessionAsync("handover-session-1", handover: true);

        // The broadcast attaches with the same token: the app's socket is replaced, the session moves.
        var broadcast = await PhoneHostAsync(quick.AttachToken, handover: true);
        var moved = await broadcast.ExpectAsync(DeskOps.Handover);
        Assert.Equal((session, "Anna Meier", DeskModes.View), (moved.Text("session"), moved.Text("viewer"), moved.Text("mode")));
        Assert.Equal("h264", moved.Data?["screen"]?["picture"]?.GetValue<string>());

        // The new host's pictures reach the viewer; the viewer's answers reach the new host.
        await broadcast.SendAsync("screen.monitor", new JsonObject { ["session"] = session, ["width"] = 1179, ["height"] = 2556 });
        Assert.Equal(1179, (await NextOpAsync(viewer, "screen.monitor")).Int("width"));
        await viewer.SendAsync("screen.ack", new JsonObject { ["seq"] = 1 });
        Assert.Equal(session, (await NextOpAsync(broadcast, "screen.ack")).Text("session"));

        // The app's socket is gone; the viewer was told nothing about it.
        Assert.Null(await app.NextAsync());
        Assert.True(await viewer.QuietAsync(TimeSpan.FromMilliseconds(500)));
    }

    [Fact]
    public async Task Without_handover_a_new_socket_of_the_host_ends_the_session_as_before()
    {
        var (quick, _, viewer, _) = await PhoneSessionAsync("handover-session-2", handover: false);
        var other = await PhoneHostAsync(quick.AttachToken, handover: true);
        Assert.Equal("screen.error", (await NextOpAsync(viewer, "screen.error")).Op);
        Assert.True(await other.QuietAsync(TimeSpan.FromMilliseconds(500)), "no desk.handover for a session whose host did not say it can");
    }

    // A phone (viewonly) with Anna's invitation, Anna watching, the session accepted and the screen open.
    private async Task<(QuickResponse Quick, Peer App, Peer Viewer, string Session)> PhoneSessionAsync(string session, bool handover, bool text = false, bool viewerText = false)
    {
        var invite = (await (await _http.SendAsync(Request(HttpMethod.Post, DeskApi.InvitesPath, Token(_anna), new InviteRequest(null)))).Content.ReadFromJsonAsync<InviteResponse>(DeskApi.Json))!;
        var registration = await _http.SendAsync(Request(HttpMethod.Post, DeskApi.QuickPath, null, new QuickRequest("Annas iPhone", DeskApi.OsIos, "0.1.0", invite.Code, Device: DeskDevices.Phone)));
        var quick = (await registration.Content.ReadFromJsonAsync<QuickResponse>(DeskApi.Json))!;
        var app = await PhoneHostAsync(quick.AttachToken, handover, text);
        await Rig.Until(() => _app.Services.GetRequiredService<DeskRegistry>().Find(quick.DeskId) is { IsConnected: true });

        var (viewerSocket, _) = await ConnectAsync(DeskApi.ScreenPath(quick.DeskId) + $"?session={session}&picture=h264&mode=view", Token(_anna));
        var viewer = new Peer(viewerSocket!);
        await viewer.SendAsync(DeskOps.Hello, viewerText ? new JsonObject { ["text"] = true } : null);
        var hello = await app.ExpectAsync(DeskOps.Hello);
        Assert.Equal(text && viewerText, hello.Data!.ContainsKey("text"));
        await app.SendAsync(DeskOps.Accepted, new JsonObject { ["session"] = session, ["mode"] = DeskModes.View });
        await NextOpAsync(viewer, DeskOps.Accepted);
        var open = await app.ExpectAsync("screen.open");
        await app.SendAsync("screen.open", new JsonObject { ["width"] = 1179, ["height"] = 2556 }, kind: "res", id: open.Id);
        await NextOpAsync(viewer, "screen.ready");
        return (quick, app, viewer, session);
    }

    private async Task<Peer> PhoneHostAsync(string token, bool handover, bool text = false)
    {
        var (socket, _) = await ConnectAsync(DeskApi.AttachPath, token);
        var host = new Peer(socket!);
        var features = new JsonArray(DeskApi.HostFeatureViewMode, DeskApi.HostFeatureViewOnly);
        if (handover)
        {
            features.Add(DeskApi.HostFeatureHandover);
        }

        if (text)
        {
            features.Add(DeskApi.HostFeatureText);
        }

        await host.SendAsync("hello", new JsonObject
        {
            ["name"] = "Annas iPhone",
            ["version"] = "0.1.0",
            ["os"] = "iOS 18.2",
            ["platform"] = "ios-arm64",
            ["autoUpdate"] = false,
            ["canUpdate"] = false,
            ["plugins"] = new JsonArray(new JsonObject { ["id"] = "screen", ["kind"] = "screen", ["title"] = "Bildschirm" }),
            ["deskFeatures"] = features,
        });
        return host;
    }

    // The next frame with this op (others - desk.mode, desk.auth ... - pass).
    private static async Task<AgentFrame> NextOpAsync(Peer peer, string op)
    {
        while (true)
        {
            var frame = await peer.NextAsync() ?? throw new InvalidOperationException($"The socket closed while waiting for {op}.");
            if (frame.Op == op)
            {
                return frame;
            }
        }
    }
}
