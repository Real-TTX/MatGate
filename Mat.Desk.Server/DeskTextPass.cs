using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mat.Remote.Contracts.Desk;
using Matgate.Agent;

namespace Mat.Desk.Server;

// Step 17 C (docs/thixdesk-plan.md): the texts of one session, passed on between the viewer and a host that says DeskApi.HostFeatureText. Only in an accepted session, never for a viewer without
// an account, only when both sides said they know texts; of a frame only the session, the id and the cleaned text go on. The text is written nowhere: not into the journal, not into the log.
// host: the socket the session is on now (it can move, step 17 B). toViewer: the viewer's queue.
internal sealed class DeskTextPass(string session, Func<AgentLink> host, Action<AgentFrame> toViewer, Func<bool> accepted, bool anonymous, Func<TimeSpan>? clock = null)
{
    private readonly DeskTextPace _fromViewer = new(clock);
    private readonly DeskTextPace _fromHost = new(clock);
    private volatile bool _viewerTakes;

    // The viewer's desk.hello said it takes texts.
    public bool ViewerTakes
    {
        get => _viewerTakes && !anonymous;
        set => _viewerTakes = value;
    }

    // Whether the host may be told that its viewer takes texts: only one that knows them (a PC's desk.hello stays as it was).
    public bool OfferedTo(AgentLink link) => ViewerTakes && Knows(link);

    public static bool Knows(AgentLink link) => link.Hello.DeskFeatures.Contains(DeskApi.HostFeatureText);

    public static bool Is(string op) => op is DeskOps.Text or DeskOps.TextState;

    public Task FromViewerAsync(AgentFrame frame) => PassAsync(frame, _fromViewer, ToHostAsync, ToViewerAsync);

    public async Task FromHostAsync(AgentFrame frame)
    {
        try
        {
            await PassAsync(frame, _fromHost, ToViewerAsync, ToHostAsync);
        }
        catch (InvalidOperationException)
        {
            // The host's socket went away while it was told why its text did not go: its end is said elsewhere.
        }
    }

    // A text goes on to the other side, or its sender hears why not; an answer ("received") goes back to the one who sent the text.
    private async Task PassAsync(AgentFrame frame, DeskTextPace pace, Func<string, object, Task> on, Func<string, object, Task> back)
    {
        var id = DeskTexts.Read(frame.Data, "id");
        if (!DeskTexts.IsId(id))
        {
            return;
        }

        var may = accepted() ? OfferedTo(host()) ? null : DeskTextRefusals.Unsupported : DeskTextRefusals.NotAccepted;
        if (frame.Op == DeskOps.TextState)
        {
            if (may is null)
            {
                var received = DeskTexts.Read(frame.Data, "state") == DeskTextStates.Received;
                await on(DeskOps.TextState, received
                    ? new DeskTextState(session, id!, DeskTextStates.Received)
                    : new DeskTextState(session, id!, DeskTextStates.Refused, Reason(DeskTexts.Read(frame.Data, "reason"))));
            }

            return;
        }

        var text = DeskTexts.Clean(DeskTexts.Read(frame.Data, "text"));
        var refusal = may ?? DeskTexts.Refusal(text) ?? (pace.Take() ? null : DeskTextRefusals.TooMany);
        if (refusal is null)
        {
            await on(DeskOps.Text, new DeskText(session, id!, text));
        }
        else
        {
            await back(DeskOps.TextState, new DeskTextState(session, id!, DeskTextStates.Refused, refusal));
        }
    }

    // What the receiver says, as far as it is a reason of the wire.
    private static string Reason(string? given) =>
        given is DeskTextRefusals.Empty or DeskTextRefusals.TooLong or DeskTextRefusals.TooMany or DeskTextRefusals.NotAccepted ? given : DeskTextRefusals.Unsupported;

    private Task ToHostAsync(string op, object message) => host().SendEventAsync(op, Data(message));

    private Task ToViewerAsync(string op, object message)
    {
        toViewer(new AgentFrame { Kind = "evt", Op = op, Data = Data(message) });
        return Task.CompletedTask;
    }

    private static JsonObject Data(object message) => JsonSerializer.SerializeToNode(message, message.GetType(), DeskApi.Json)!.AsObject();
}

// At most DeskTexts.PerMinute texts in any minute.
internal sealed class DeskTextPace(Func<TimeSpan>? clock = null)
{
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    private readonly Func<TimeSpan> _clock = clock ?? (() => Stopwatch.GetElapsedTime(0));
    private readonly Queue<TimeSpan> _sent = new();

    public bool Take()
    {
        lock (_sent)
        {
            var now = _clock();
            while (_sent.TryPeek(out var first) && now - first >= Minute)
            {
                _sent.Dequeue();
            }

            if (_sent.Count >= DeskTexts.PerMinute)
            {
                return false;
            }

            _sent.Enqueue(now);
            return true;
        }
    }
}
