using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Mat.Remote.Contracts.Desk;

namespace Matgate.Agent.Desk;

// Step 14 B for a device that an app or a QuickDesk session set up (the installed agent, DeskManaged): there is no handshake on such a device - the server lets a viewer in - and nobody to
// ask at the PC. So the device takes USB devices only when its setup allowed it (matgate-agent setup --desk --usb, AgentConfig.UsbAllowed: the question is answered "yes" by that setting) and
// the tray shows each attached device. The rules are those of DeskGate: only a session whose screen is open on this connection, only while it controls (screen.open without viewOnly, a later
// screen.mode), and the device is detached when the session watches only, closes or its connection goes. An anonymous viewer never reaches a device (the server holds to that).
// The plugin wraps the screen plugin of the device and passes everything else on unchanged.
public sealed class DeskDeviceUsbPlugin(IAgentPlugin screen, DeskUsb usb) : IAgentPlugin
{
    private readonly ConcurrentDictionary<string, Session> _sessions = new();

    private sealed record Session(Func<AgentFrame, Task> Send, string Viewer, bool ViewOnly);

    public void Describe(JsonArray plugins, JsonObject hello)
    {
        screen.Describe(plugins, hello);
        if (usb.Offered)
        {
            if (hello["deskFeatures"] is not JsonArray features)
            {
                features = [];
                hello["deskFeatures"] = features;
            }

            features.Add(DeskApi.HostFeatureUsb);
        }
    }

    public bool Answers(string op) => screen.Answers(op);

    public async Task<AgentFrame> AnswerAsync(AgentFrame request, Func<AgentFrame, Task> send, CancellationToken cancellationToken)
    {
        var answer = await screen.AnswerAsync(request, send, cancellationToken);
        if (request.Op == "screen.open" && answer.Error is null && (answer.Text("session") ?? request.Text("session")) is { } session)
        {
            _sessions[session] = new Session(send, DeskPermanentHost.Clean(request.Text("viewer"), "?"), request.Bool("viewOnly"));
            if (request.Bool("viewOnly"))
            {
                await usb.EndSessionAsync(session, DeskUsbReasons.ViewOnly);
            }
        }

        return answer;
    }

    public bool TakesEvent(string op) => DeskUsbOps.IsUsb(op) || screen.TakesEvent(op);

    public async Task EventAsync(AgentFrame frame, Func<AgentFrame, Task> send)
    {
        var id = frame.Text("session");
        if (DeskUsbOps.IsUsb(frame.Op))
        {
            if (!DeskUsbOps.FromViewer(frame.Op) || id is null || !_sessions.TryGetValue(id, out var session) || !Equals(session.Send, send))
            {
                return;
            }

            var refusal = session.ViewOnly ? DeskUsbReasons.ViewOnly : null;
            if (refusal is not null && frame.Op is DeskUsbOps.Data or DeskUsbOps.Ack)
            {
                return;
            }

            await usb.EventAsync(frame, id, session.Viewer, send, refusal);
            return;
        }

        if (id is not null && _sessions.TryGetValue(id, out var known) && Equals(known.Send, send))
        {
            if (frame.Op == ViewOnly.ModeEvent)
            {
                var viewOnly = frame.Bool("viewOnly");
                _sessions[id] = known with { ViewOnly = viewOnly };
                if (viewOnly)
                {
                    await usb.EndSessionAsync(id, DeskUsbReasons.ViewOnly);
                }
            }
            else if (frame.Op == "screen.close")
            {
                // The screen closes first; the devices end after it (the controller lets go of them in the background).
                _sessions.TryRemove(id, out _);
                await screen.EventAsync(frame, send);
                await usb.EndSessionAsync(id, DeskUsbReasons.Ended);
                return;
            }
        }

        await screen.EventAsync(frame, send);
    }

    public void Detached(Func<AgentFrame, Task> send)
    {
        foreach (var (id, session) in _sessions)
        {
            if (Equals(session.Send, send))
            {
                _sessions.TryRemove(id, out _);
            }
        }

        usb.EndConnection(send);
        screen.Detached(send);
    }
}
