using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mat.Remote.Contracts.Desk;
using Matgate.Agent;
using Matgate.Agent.Desk;
using Xunit;

namespace Matgate.DeskHost.Tests;

// Step 15: the direct connection in the local network (DeskLan, DeskLanPlugin) - on 127.0.0.1 (DeskLanAddresses.AllowLoopback), so no firewall asks. The inner plugin is a
// fake screen: it records what reaches it and sends what the test makes it send.
[Collection("DeskLan")]
public sealed class DeskLanTests : IDisposable
{
    private const string Session = "lan-session-0001";
    private static readonly string[] Loopback = ["127.0.0.1"];

    private readonly RecordingScreen _screen = new();
    private readonly ConcurrentQueue<AgentFrame> _toViewer = new();

    public DeskLanTests() => DeskLanAddresses.AllowLoopback = true;

    // Left on: the end-to-end tests of the same run need it too, and it only ever widens what tests may dial.
    public void Dispose()
    {
    }

    private Task ToViewer(AgentFrame frame)
    {
        _toViewer.Enqueue(frame);
        return Task.CompletedTask;
    }

    private async Task<DeskLanPlugin> OpenAsync(DeskLanOptions? options = null)
    {
        var plugin = new DeskLanPlugin(_screen, options ?? new DeskLanOptions { CheckCodecHere = false });
        var answer = await plugin.AnswerAsync(new AgentFrame { Id = 1, Kind = "req", Op = "screen.open", Data = new JsonObject { ["session"] = Session } }, ToViewer, CancellationToken.None);
        Assert.Null(answer.Error);
        return plugin;
    }

    private static AgentFrame Event(string op, JsonObject? data = null)
    {
        data ??= [];
        data["session"] ??= Session;
        return new AgentFrame { Kind = "evt", Op = op, Data = data };
    }

    private async Task<AgentFrame> WaitForViewer(Func<AgentFrame, bool> match, string what)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < until)
        {
            if (_toViewer.FirstOrDefault(match) is { } found)
            {
                return found;
            }

            await Task.Delay(20);
        }

        throw new TimeoutException("Nothing came to the viewer: " + what + ". Got: " + string.Join(", ", _toViewer.Select(frame => frame.Op + " " + frame.Data?.ToJsonString())));
    }

    private static Func<AgentFrame, bool> State(string state) => frame => frame.Op == DeskLanOps.State && frame.Text("state") == state;

    [Fact]
    public async Task The_viewer_dials_the_host_and_the_picture_goes_directly()
    {
        var plugin = await OpenAsync(new DeskLanOptions { CheckCodecHere = false, Listen = true, OpenListener = () => DeskLanListener.Open(Loopback, System.Net.IPAddress.Loopback) });
        await plugin.EventAsync(Event(DeskLanOps.Request, new JsonObject { ["quality"] = "balanced" }), ToViewer);
        var offer = await WaitForViewer(frame => frame.Op == DeskLanOps.Offer, "the offer");
        var endpoint = offer.Data!["listen"].Deserialize<DeskLanEndpoint>(DeskApi.Json);
        Assert.NotNull(endpoint);
        Assert.Null(endpoint!.Problem());

        using var viewer = await DeskLan.DialAsync(endpoint, Session, CancellationToken.None);
        Assert.NotNull(viewer);
        await WaitForViewer(State(DeskLanStates.Direct), "direct");
        await _screen.WaitFor(frame => frame.Op == DeskLanOps.Use && frame.Bool("on") && frame.Text("quality") == "balanced", "the switch to PyroWave");
        Assert.Equal(Session, plugin.DirectSession);

        // A picture of PyroWave: on the direct connection, not to the server.
        var server = _toViewer.Count;
        await _screen.SendAsync(Event("screen.video", new JsonObject { ["seq"] = 1, ["picture"] = DeskApi.PicturePyrowave }), new byte[] { 1, 2, 3 });
        var picture = await viewer!.ReceiveAsync();
        Assert.Equal("screen.video", picture!.Op);
        Assert.Equal(new byte[] { 1, 2, 3 }, picture.Payload.ToArray());
        Assert.DoesNotContain(_toViewer, frame => frame.Op == "screen.video");

        // H.264 goes to the server as ever.
        await _screen.SendAsync(Event("screen.video", new JsonObject { ["seq"] = 2L }), new byte[] { 9 });
        Assert.Contains(_toViewer, frame => frame.Op == "screen.video" && frame.Long("seq") == 2);

        // The viewer's acknowledgement and input come in as from the session's connection; anything else on the direct connection is dropped.
        await viewer.SendAsync(new AgentFrame { Kind = "evt", Op = "screen.ack", Data = new JsonObject { ["seq"] = 1, ["session"] = "someone-else" } });
        await viewer.SendAsync(new AgentFrame { Kind = "evt", Op = "screen.clip.set", Data = new JsonObject { ["text"] = "nope" } });
        await viewer.SendAsync(new AgentFrame { Kind = "evt", Op = DeskLanOps.Use, Data = new JsonObject { ["on"] = true } });
        await viewer.SendAsync(new AgentFrame { Kind = "evt", Op = "screen.input", Data = new JsonObject { ["t"] = "m", ["x"] = 5, ["y"] = 6 } });
        var input = await _screen.WaitFor(frame => frame.Op == "screen.input", "the input");
        Assert.Equal(Session, input.Text("session"));
        Assert.Equal((Func<AgentFrame, Task>)ToViewer, _screen.SenderOf(input));
        var ack = await _screen.WaitFor(frame => frame.Op == "screen.ack", "the acknowledgement");
        Assert.Equal(Session, ack.Text("session"));
        Assert.DoesNotContain(_screen.Events, frame => frame.Op == "screen.clip.set");
        Assert.Single(_screen.Events, frame => frame.Op == DeskLanOps.Use);

        // The viewer goes: back to the server's path.
        viewer.Dispose();
        await WaitForViewer(frame => State(DeskLanStates.Ended)(frame) && frame.Text("reason") == DeskLanReasons.Lost, "ended");
        await _screen.WaitFor(frame => frame.Op == DeskLanOps.Use && !frame.Bool("on"), "the switch back");
        Assert.Null(plugin.DirectSession);
        _toViewer.Clear();
        await _screen.SendAsync(Event("screen.video", new JsonObject { ["seq"] = 3, ["picture"] = DeskApi.PicturePyrowave }), new byte[] { 1 });
        Assert.DoesNotContain(_toViewer, frame => frame.Op == "screen.video");
    }

    [Fact]
    public async Task The_host_dials_a_viewer_that_listens()
    {
        // QuickDesk: the host does not listen.
        await OpenAsync(new DeskLanOptions { CheckCodecHere = false, Listen = false });
        using var listener = DeskLanListener.Open(Loopback, System.Net.IPAddress.Loopback);
        Assert.NotNull(listener);
        var accepting = listener!.AcceptAsync(Session, CancellationToken.None);
        var request = JsonSerializer.SerializeToNode(new DeskLanRequest(Session, listener.Endpoint), DeskApi.Json)!.AsObject();
        await new DeskLanPlugin(_screen).EventAsync(Event(DeskLanOps.Request, request), ToViewer); // another plugin knows no such session: nothing happens
        Assert.Empty(_toViewer);

        var plugin = await OpenAsync(new DeskLanOptions { CheckCodecHere = false, Listen = false });
        await plugin.EventAsync(Event(DeskLanOps.Request, request), ToViewer);
        var offer = await WaitForViewer(frame => frame.Op == DeskLanOps.Offer, "the offer");
        Assert.Null(offer.Data!["listen"]);
        using var connection = await accepting.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.NotNull(connection);
        await WaitForViewer(State(DeskLanStates.Direct), "direct");

        // The viewer stops it: the host switches back and says so.
        await plugin.EventAsync(Event(DeskLanOps.Stop), ToViewer);
        await WaitForViewer(frame => State(DeskLanStates.Ended)(frame) && frame.Text("reason") == DeskLanReasons.Viewer, "ended by the viewer");
        await _screen.WaitFor(frame => frame.Op == DeskLanOps.Use && !frame.Bool("on"), "the switch back");
    }

    [Fact]
    public async Task A_wrong_token_or_certificate_gets_nowhere()
    {
        using var listener = DeskLanListener.Open(Loopback, System.Net.IPAddress.Loopback);
        Assert.NotNull(listener);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var accepting = listener!.AcceptAsync(Session, stop.Token);

        Assert.Null(await DeskLan.DialAsync(listener.Endpoint with { Token = DeskLan.NewToken() }, Session, CancellationToken.None));
        Assert.Null(await DeskLan.DialAsync(listener.Endpoint with { Certificate = new string('a', 64) }, Session, CancellationToken.None));
        Assert.Null(await DeskLan.DialAsync(listener.Endpoint, "another-session-01", CancellationToken.None));
        Assert.False(accepting.IsCompleted);

        using var right = await DeskLan.DialAsync(listener.Endpoint, Session, CancellationToken.None);
        Assert.NotNull(right);
        using var accepted = await accepting;
        Assert.NotNull(accepted);
    }

    [Fact]
    public async Task Outside_words_never_switch_the_picture_and_some_sessions_never_get_it()
    {
        var plugin = await OpenAsync();
        await plugin.EventAsync(Event(DeskLanOps.Use, new JsonObject { ["on"] = true }), ToViewer);
        await plugin.EventAsync(Event(DeskLanOps.State, new JsonObject { ["state"] = "direct" }), ToViewer);
        Assert.Empty(_screen.Events);

        // A picture of PyroWave without a direct connection: dropped.
        await _screen.SendAsync(Event("screen.video", new JsonObject { ["picture"] = DeskApi.PicturePyrowave }), new byte[] { 1 });
        Assert.Empty(_toViewer);

        // Switched off, anonymous: unavailable, with the reason.
        var off = new DeskLanPlugin(_screen, new DeskLanOptions { Enabled = false, CheckCodecHere = false });
        await off.AnswerAsync(new AgentFrame { Id = 2, Kind = "req", Op = "screen.open", Data = new JsonObject { ["session"] = Session } }, ToViewer, CancellationToken.None);
        await off.EventAsync(Event(DeskLanOps.Request), ToViewer);
        await WaitForViewer(frame => State(DeskLanStates.Unavailable)(frame) && frame.Text("reason") == DeskLanReasons.Off, "off");

        _toViewer.Clear();
        var anonymous = new DeskLanPlugin(_screen, new DeskLanOptions { CheckCodecHere = false, Listen = true, IsAnonymous = _ => true });
        await anonymous.AnswerAsync(new AgentFrame { Id = 3, Kind = "req", Op = "screen.open", Data = new JsonObject { ["session"] = Session } }, ToViewer, CancellationToken.None);
        await anonymous.EventAsync(Event(DeskLanOps.Request), ToViewer);
        await WaitForViewer(frame => State(DeskLanStates.Unavailable)(frame) && frame.Text("reason") == DeskLanReasons.Anonymous, "anonymous");
        Assert.DoesNotContain(_toViewer, frame => frame.Op == DeskLanOps.Offer);

        // A host that says "lan" in its features and its hello.
        _toViewer.Clear();
        await _screen.SendAsync(Event(DeskSessionOps.Features, new JsonObject { ["clipboard"] = true }), default);
        Assert.True(_toViewer.Single().Bool("lan"));
        var hello = new JsonObject { ["deskFeatures"] = new JsonArray("viewmode") };
        plugin.Describe([], hello);
        Assert.Contains("lan", hello["deskFeatures"]!.AsArray().Select(feature => feature!.GetValue<string>()));
    }

    [Fact]
    public void Only_private_addresses_count_as_the_local_network()
    {
        Assert.True(DeskLanAddresses.IsLocal("192.168.1.20"));
        Assert.True(DeskLanAddresses.IsLocal("10.0.0.5"));
        Assert.True(DeskLanAddresses.IsLocal("172.20.3.4"));
        Assert.False(DeskLanAddresses.IsLocal("172.32.0.1"));
        Assert.False(DeskLanAddresses.IsLocal("100.100.1.1"));
        Assert.False(DeskLanAddresses.IsLocal("8.8.8.8"));
        Assert.False(DeskLanAddresses.IsPrivate(System.Net.IPAddress.Loopback));
        Assert.False(DeskLanAddresses.IsPrivate(System.Net.IPAddress.Parse("169.254.3.3")));
        Assert.False(DeskLanAddresses.IsLocal("fd00::1"));
        Assert.False(DeskLanAddresses.IsLocal("192.168.001.020"));
        Assert.All(DeskLan.LocalAddresses(), address => Assert.True(DeskLanAddresses.IsLocal(address)));
        var endpoint = new DeskLanEndpoint(["192.168.1.20"], 50000, DeskLan.NewToken(), new string('0', 64));
        Assert.Null(endpoint.Problem());
        Assert.Equal("addresses", (endpoint with { Addresses = ["8.8.8.8"] }).Problem());
        Assert.Equal("port", (endpoint with { Port = 0 }).Problem());
        Assert.Equal("token", (endpoint with { Token = "short" }).Problem());
        Assert.Equal("certificate", (endpoint with { Certificate = "xyz" }).Problem());
    }

    // The screen behind the direct connection, as a plugin: what reaches it, and a way to send as the screen does (through the send it got with screen.open).
    private sealed class RecordingScreen : IAgentPlugin
    {
        private readonly ConcurrentDictionary<AgentFrame, Func<AgentFrame, Task>> _senders = new();
        private Func<AgentFrame, Task>? _send;

        public ConcurrentQueue<AgentFrame> Events { get; } = new();

        public Func<AgentFrame, Task> SenderOf(AgentFrame frame) => _senders[frame];

        public Task SendAsync(AgentFrame frame, ReadOnlyMemory<byte> payload)
        {
            frame.Payload = payload;
            return _send!(frame);
        }

        public async Task<AgentFrame> WaitFor(Func<AgentFrame, bool> match, string what)
        {
            var until = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < until)
            {
                if (Events.FirstOrDefault(match) is { } found)
                {
                    return found;
                }

                await Task.Delay(20);
            }

            throw new TimeoutException("Nothing reached the screen: " + what);
        }

        public void Describe(JsonArray plugins, JsonObject hello)
        {
        }

        public bool Answers(string op) => op == "screen.open";

        public Task<AgentFrame> AnswerAsync(AgentFrame request, Func<AgentFrame, Task> send, CancellationToken cancellationToken)
        {
            _send = send;
            return Task.FromResult(new AgentFrame { Id = request.Id, Kind = "res", Op = request.Op, Data = new JsonObject { ["session"] = request.Text("session") } });
        }

        public bool TakesEvent(string op) => op.StartsWith("screen.", StringComparison.Ordinal);

        public Task EventAsync(AgentFrame frame, Func<AgentFrame, Task> send)
        {
            _senders[frame] = send;
            Events.Enqueue(frame);
            return Task.CompletedTask;
        }

        public void Detached(Func<AgentFrame, Task> send)
        {
        }
    }
}

[CollectionDefinition("DeskLan", DisableParallelization = true)]
public sealed class DeskLanCollection;
