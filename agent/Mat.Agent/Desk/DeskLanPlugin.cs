using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mat.Remote.Contracts.Desk;
using Matgate.Display.Video;

namespace Matgate.Agent.Desk;

// Step 15 (docs/thixdesk-plan.md): the host's side of the direct connection in the local network, right around the plugin that holds the screen (ScreenAgentPlugin) -
// inside the desk gate, which keeps its bookkeeping of which connection a session belongs to and checks every event before it gets here:
//  - what arrives on the direct connection (DeskLanOps.DirectFromViewer: acknowledgements, key requests, input) goes in at the gate again (DeskLanOptions.Inbound =
//    DeskGate.DirectEventAsync) exactly as if the server had sent it on the session's connection - so it is held to the session's mode and paused while a question is
//    open, as everything else; without a gate (an installed device) it goes to the screen, which holds a watching session to watching itself;
//  - what the screen sends (DeskLanOps.DirectFromHost with "picture": "pyrowave") goes out on the direct connection and nowhere else - without one it is dropped;
//  - it alone switches the session's picture: DeskLanOps.Use { on, quality } into the inner plugin (the screen session's UseLan). The same op from outside is dropped
//    here, so no viewer and no server can switch a session to PyroWave while its pictures would go over the server.
// A session gets the direct connection when its viewer asks (DeskLanOps.Request) after its screen opened on this connection; never for an anonymous viewer, at most one
// session at a time. The host listens only where Options.Listen allows it (a program that may open a port without a question of the firewall); it always dials the
// viewer's endpoint when the viewer offers one.
public sealed class DeskLanPlugin : IAgentPlugin
{
    private readonly IAgentPlugin _inner;
    private readonly DeskLanOptions _options;
    private readonly ConcurrentDictionary<string, LanSession> _sessions = new();
    private readonly ConcurrentDictionary<Func<AgentFrame, Task>, Func<AgentFrame, Task>> _wrapped = new();

    public DeskLanPlugin(IAgentPlugin inner, DeskLanOptions? options = null)
    {
        _inner = inner;
        _options = options ?? new DeskLanOptions();
    }

    // Whether the host offers the direct connection at all (the gate names it in its hello's "deskFeatures").
    public bool Enabled => _options.Enabled;

    // The session whose pictures go directly right now (null: none) - for the person's notice and the tests.
    public string? DirectSession => _sessions.Values.FirstOrDefault(session => session.Connection is { IsOpen: true })?.Id;

    public event Action? Changed;

    public void Describe(JsonArray plugins, JsonObject hello)
    {
        _inner.Describe(plugins, hello);
        if (_options.Enabled && hello["deskFeatures"] is JsonArray features && !features.Any(feature => feature?.GetValue<string>() == DeskApi.HostFeatureLan))
        {
            features.Add(DeskApi.HostFeatureLan);
        }
    }

    public bool Answers(string op) => _inner.Answers(op);

    public async Task<AgentFrame> AnswerAsync(AgentFrame request, Func<AgentFrame, Task> send, CancellationToken cancellationToken)
    {
        var answer = await _inner.AnswerAsync(request, Wrap(send), cancellationToken);
        if (request.Op == "screen.open" && answer.Error is null && (answer.Text("session") ?? request.Text("session")) is { Length: > 0 } session)
        {
            // A screen that opens again (another monitor, a new helper) keeps a direct connection it has; a new screen of another connection starts without one.
            if (!_sessions.TryGetValue(session, out var known) || known.Send != send)
            {
                if (known is not null)
                {
                    await EndAsync(known, DeskLanReasons.Lost, tell: false);
                }

                _sessions[session] = new LanSession(session, send);
            }
        }

        return answer;
    }

    public bool TakesEvent(string op) => DeskLanOps.IsLan(op) || op == DeskLanOps.Use || _inner.TakesEvent(op);

    public async Task EventAsync(AgentFrame frame, Func<AgentFrame, Task> send)
    {
        switch (frame.Op)
        {
            case DeskLanOps.Use:
                // Only this layer switches the picture.
                return;
            case DeskLanOps.Request:
                if (frame.Text("session") is { } asking && _sessions.TryGetValue(asking, out var requested) && requested.Send == send)
                {
                    _ = Task.Run(() => StartAsync(requested, frame));
                }

                return;
            case DeskLanOps.Stop:
                if (frame.Text("session") is { } stopping && _sessions.TryGetValue(stopping, out var stopped) && stopped.Send == send)
                {
                    await EndAsync(stopped, DeskLanReasons.Viewer, tell: true);
                }

                return;
            case DeskLanOps.Offer or DeskLanOps.State:
                // The host's own words; a viewer has no business sending them.
                return;
            case "screen.close":
                if (frame.Text("session") is { } closing && _sessions.TryRemove(closing, out var closed))
                {
                    await EndAsync(closed, DeskLanReasons.Lost, tell: false);
                }

                break;
        }

        await _inner.EventAsync(frame, send);
    }

    public void Detached(Func<AgentFrame, Task> send)
    {
        foreach (var session in _sessions.Values.Where(session => session.Send == send).ToList())
        {
            _sessions.TryRemove(session.Id, out _);
            EndAsync(session, DeskLanReasons.Lost, tell: false).GetAwaiter().GetResult();
        }

        _wrapped.TryRemove(send, out _);
        _inner.Detached(send);
    }

    // The send of a connection as the screen gets it: pictures of the direct connection go there, the host's features say "lan", a screen that cannot run the codec
    // ends the direct connection. One delegate per connection (the gate keeps its guard per delegate).
    private Func<AgentFrame, Task> Wrap(Func<AgentFrame, Task> send) => _wrapped.GetOrAdd(send, original => frame => FromScreenAsync(frame, original));

    private async Task FromScreenAsync(AgentFrame frame, Func<AgentFrame, Task> send)
    {
        var id = frame.Text("session");
        if (DeskLanOps.DirectFromHost(frame.Op) && frame.Text("picture") == DeskApi.PicturePyrowave)
        {
            if (id is not null && _sessions.TryGetValue(id, out var session) && session.Connection is { IsOpen: true } connection)
            {
                try
                {
                    await connection.SendAsync(frame);
                }
                catch (Exception exception) when (exception is IOException or ObjectDisposedException or OperationCanceledException or InvalidDataException or NotSupportedException)
                {
                    _ = EndAsync(session, DeskLanReasons.Lost, tell: true);
                }
            }

            // Never over the server.
            return;
        }

        if (frame.Op == DeskLanOps.State && id is not null && frame.Text("state") == DeskLanStates.Unavailable && _sessions.TryGetValue(id, out var refused))
        {
            // The screen found that the codec does not run (DeskLanReasons.Codec): the connection goes, the viewer hears it from the screen's own state.
            await EndAsync(refused, DeskLanReasons.Codec, tell: false);
        }
        else if (frame.Op == DeskSessionOps.Features && frame.Data is { } features && _options.Enabled)
        {
            features["lan"] = true;
        }

        await send(frame);
    }

    private async Task StartAsync(LanSession session, AgentFrame frame)
    {
        if (!session.TryBegin())
        {
            return;
        }

        try
        {
            var problem = ProblemFor(session, frame, out var request);
            if (problem is not null)
            {
                await TellAsync(session, DeskLanStates.Unavailable, problem);
                session.Finish();
                return;
            }

            using var listener = _options.Listen ? (_options.OpenListener ?? (() => DeskLanListener.Open()))() : null;
            var theirs = request?.Listen is { } endpoint && endpoint.Problem() is null ? endpoint : null;
            if (listener is null && theirs is null)
            {
                await TellAsync(session, DeskLanStates.Unavailable, DeskLanReasons.NoAddress);
                session.Finish();
                return;
            }

            await session.Send(Message(DeskLanOps.Offer, new DeskLanOffer(session.Id, listener?.Endpoint)));
            await TellAsync(session, DeskLanStates.Connecting, null);
            var connection = await DeskLan.ConnectAsync(listener, theirs, session.Id, session.Stopping);
            if (connection is null)
            {
                await TellAsync(session, DeskLanStates.Unavailable, session.Stopping.IsCancellationRequested ? DeskLanReasons.Viewer : DeskLanReasons.Unreachable);
                session.Finish();
                return;
            }

            if (!_sessions.TryGetValue(session.Id, out var current) || current != session || !session.Attach(connection))
            {
                connection.Dispose();
                return;
            }

            AgentLog.Write($"Screen: direct connection with {connection.Remote} for session {session.Id}, picture PyroWave");
            await UseAsync(session, true, request?.Quality);
            await TellAsync(session, DeskLanStates.Direct, null);
            Changed?.Invoke();
            await ReceiveAsync(session, connection);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            AgentLog.Write("Screen: the direct connection failed - " + exception.Message);
            await EndAsync(session, DeskLanReasons.Lost, tell: true);
        }
    }

    // Null when this session may have the direct connection, else the reason (DeskLanReasons).
    private string? ProblemFor(LanSession session, AgentFrame frame, out DeskLanRequest? request)
    {
        request = null;
        if (!_options.Enabled || _options.Allowed?.Invoke() == false)
        {
            return DeskLanReasons.Off;
        }

        if (_options.IsAnonymous?.Invoke(session.Id) == true)
        {
            return DeskLanReasons.Anonymous;
        }

        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux())
        {
            return DeskLanReasons.Platform;
        }

        if (_options.CheckCodecHere && !Pyrowave.Available)
        {
            return DeskLanReasons.Codec;
        }

        if (_sessions.Values.Any(other => other != session && other.Connection is { IsOpen: true }))
        {
            return DeskLanReasons.Busy;
        }

        try
        {
            request = frame.Data?.Deserialize<DeskLanRequest>(DeskApi.Json);
        }
        catch (JsonException)
        {
            return DeskLanReasons.BadRequest;
        }

        if (request?.Listen is { } listen && listen.Problem() is not null)
        {
            // An endpoint that is not in the local network is not dialed; without one of ours, nothing is left.
            request = request with { Listen = null };
        }

        return null;
    }

    // What comes on the direct connection: only acknowledgements, key requests and input of this session, into the inner plugin as from the session's connection.
    private async Task ReceiveAsync(LanSession session, DeskLanConnection connection)
    {
        try
        {
            while (true)
            {
                var frame = await connection.ReceiveAsync(session.Stopping);
                if (frame is null)
                {
                    break;
                }

                if (frame.Kind != "evt" || !DeskLanOps.DirectFromViewer(frame.Op))
                {
                    continue;
                }

                frame.Data ??= [];
                frame.Data["session"] = session.Id;
                await (_options.Inbound?.Invoke(frame) ?? _inner.EventAsync(frame, session.Send));
            }
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or JsonException or OperationCanceledException or ObjectDisposedException)
        {
        }

        await EndAsync(session, DeskLanReasons.Lost, tell: true);
    }

    private async Task EndAsync(LanSession session, string reason, bool tell)
    {
        var connection = session.Stop();
        if (connection is null)
        {
            return;
        }

        connection.Dispose();
        AgentLog.Write($"Screen: direct connection of session {session.Id} ended ({reason})");
        try
        {
            await UseAsync(session, false, null);
            if (tell)
            {
                await TellAsync(session, DeskLanStates.Ended, reason);
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The session itself is gone: nothing left to switch back.
        }

        Changed?.Invoke();
    }

    private Task UseAsync(LanSession session, bool on, string? quality) =>
        _inner.EventAsync(new AgentFrame { Kind = "evt", Op = DeskLanOps.Use, Data = new JsonObject { ["session"] = session.Id, ["on"] = on, ["quality"] = quality } }, session.Send);

    private static Task TellAsync(LanSession session, string state, string? reason) => session.Send(Message(DeskLanOps.State, new DeskLanState(session.Id, state, reason)));

    private static AgentFrame Message<T>(string op, T data) => new()
    {
        Kind = "evt",
        Op = op,
        Data = JsonSerializer.SerializeToNode(data, DeskApi.Json)!.AsObject(),
    };

    private sealed class LanSession(string id, Func<AgentFrame, Task> send)
    {
        private readonly object _gate = new();
        private CancellationTokenSource _stopping = new();
        private bool _busy;

        public string Id { get; } = id;

        public Func<AgentFrame, Task> Send { get; } = send;

        public DeskLanConnection? Connection { get; private set; }

        public CancellationToken Stopping
        {
            get
            {
                lock (_gate)
                {
                    return _stopping.Token;
                }
            }
        }

        // One attempt at a time; a request while one runs or stands is ignored.
        public bool TryBegin()
        {
            lock (_gate)
            {
                if (_busy)
                {
                    return false;
                }

                _busy = true;
                if (_stopping.IsCancellationRequested)
                {
                    _stopping = new CancellationTokenSource();
                }

                return true;
            }
        }

        public void Finish()
        {
            lock (_gate)
            {
                _busy = false;
            }
        }

        public bool Attach(DeskLanConnection connection)
        {
            lock (_gate)
            {
                if (_stopping.IsCancellationRequested)
                {
                    return false;
                }

                Connection = connection;
                return true;
            }
        }

        // Stops an attempt and takes the connection away; the connection (null: there was none) is the caller's to close.
        public DeskLanConnection? Stop()
        {
            lock (_gate)
            {
                _stopping.Cancel();
                var connection = Connection;
                Connection = null;
                _busy = false;
                return connection;
            }
        }
    }
}

// What the host program allows (step 15).
public sealed class DeskLanOptions
{
    // The direct connection at all (the host says "lan" in its hello and its features).
    public bool Enabled { get; init; } = true;

    // It may open a port on the local network. Only where that does not make the firewall ask the person (an installed agent with its rule, ThixDesk after setup);
    // QuickDesk only dials the viewer.
    public bool Listen { get; init; }

    // Checks PyroWave in this process before it offers anything (a host that captures in the same process). An agent service that captures in a helper process leaves
    // it to the helper, which answers "unavailable"/"codec" when it cannot.
    public bool CheckCodecHere { get; init; } = true;

    // The person's switch, asked at each request (null: on).
    public Func<bool>? Allowed { get; init; }

    // Whether a session's viewer has no account (the desk gate knows); such a session never gets the direct connection.
    public Func<string, bool>? IsAnonymous { get; init; }

    // Where what arrives on the direct connection goes: the desk gate (DeskGate.DirectEventAsync), so it passes the gate's checks. Null: into the screen itself.
    public Func<AgentFrame, Task>? Inbound { get; init; }

    // Tests: the listener to use instead of DeskLanListener.Open() (one on 127.0.0.1, which no firewall asks about).
    public Func<DeskLanListener?>? OpenListener { get; init; }
}
