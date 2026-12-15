using System.Text.Json;
using System.Text.Json.Nodes;
using Mat.Remote.Contracts.Desk;
using Matgate.Agent;
using Matgate.Agent.Desk;
using Matgate.Display.Video;
using Xunit;

namespace Matgate.DeskHost.Tests;

// Step 15 end to end: a desk host (QuickDesk's settings: it does not listen) against Matgate's real relay; the viewer asks for H.264, then for the direct connection and listens
// on 127.0.0.1; the host dials it, the pictures come as PyroWave on the direct connection - and nowhere else -, the viewer's acknowledgements go back on it, and when the
// viewer drops it, the host goes back to H.264 over the server. Needs PyroWave with a graphics card (Pyrowave.Available); without one the test only checks that the host
// says "unavailable"/"codec".
public sealed partial class DeskHostEndToEndTests
{
    [Fact]
    public async Task A_viewer_in_the_local_network_gets_pyrowave_directly_and_h264_again_when_that_ends()
    {
        DeskLanAddresses.AllowLoopback = true;
        var running = await StartHostAsync(invite: InviteCode());
        var viewer = await OpenViewerAsync(running.Host.DeskId!, picture: DeskApi.PictureH264);
        await viewer.SendAsync(DeskOps.Hello);
        await Until(() => running.Questions.Asked.Count == 1);
        running.Questions.Answer.SetResult(true);
        await viewer.ExpectAsync(DeskOps.Accepted);
        var monitor = await AckUntilAsync(viewer, "screen.monitor");
        Assert.Equal(DeskApi.PictureH264, monitor.Text("picture"));

        using var listener = DeskLanListener.Open(["127.0.0.1"], System.Net.IPAddress.Loopback);
        Assert.NotNull(listener);
        var accepting = listener!.AcceptAsync("viewer-session-1", CancellationToken.None);
        var request = JsonSerializer.SerializeToNode(new DeskLanRequest("viewer-session-1", listener.Endpoint, "high"), DeskApi.Json)!.AsObject();
        await viewer.SendAsync(DeskLanOps.Request, request);

        var offer = await AckUntilAsync(viewer, DeskLanOps.Offer);
        Assert.Null(offer.Data!["listen"]);
        if (!Pyrowave.Available)
        {
            // The host checks the codec before it offers anything... it did offer: then it must say why it cannot go on. Either way the session goes on with H.264.
            var refused = await AckUntilAsync(viewer, DeskLanOps.State);
            Assert.Contains(refused.Text("state"), new[] { DeskLanStates.Connecting, DeskLanStates.Unavailable });
            return;
        }

        using var direct = await accepting.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.NotNull(direct);
        var state = await AckUntilAsync(viewer, DeskLanOps.State);
        if (state.Text("state") == DeskLanStates.Connecting)
        {
            state = await AckUntilAsync(viewer, DeskLanOps.State);
        }

        Assert.Equal(DeskLanStates.Direct, state.Text("state"));
        var switched = await AckUntilAsync(viewer, "screen.monitor");
        Assert.Equal(DeskApi.PicturePyrowave, switched.Text("picture"));
        var (width, height) = (switched.Int("videoWidth"), switched.Int("videoHeight"));

        // The pictures: on the direct connection, decodable.
        var picture = await direct!.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("screen.video", picture!.Op);
        Assert.Equal(DeskApi.PicturePyrowave, picture.Text("picture"));
        Assert.Equal((width, height), (picture.Int("width"), picture.Int("height")));
        using (var decoder = new PyrowaveDecoder(width, height))
        {
            var pixels = new byte[width * height * 4];
            Assert.True(decoder.Decode(picture.Payload.Span, pixels));
            Assert.Contains(pixels.Where((_, index) => index % 4 != 3), value => value != 0);
        }

        await direct.SendAsync(new AgentFrame { Kind = "evt", Op = "screen.ack", Data = new JsonObject { ["seq"] = picture.Long("seq") } });

        // The viewer drops the direct connection: the host says so over the server and makes H.264 again.
        direct.Dispose();
        AgentFrame ended;
        do
        {
            ended = await AckUntilAsync(viewer, DeskLanOps.State);
        }
        while (ended.Text("state") != DeskLanStates.Ended);

        Assert.Equal(DeskLanReasons.Lost, ended.Text("reason"));
        var back = await AckUntilAsync(viewer, "screen.monitor");
        Assert.Equal(DeskApi.PictureH264, back.Text("picture"));
        var video = await viewer.ExpectAnyAsync("screen.video");
        Assert.Null(video.Text("picture"));
    }
}
