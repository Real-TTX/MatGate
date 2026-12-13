using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Mat.Remote.Contracts.Desk;
using Matgate.Agent;

namespace Mat.Desk.Server;

// Step 14 B: the journal lines of the USB devices of one session - "Desk USB attached" when the host says a device is attached, "Desk USB detached" when it says it is gone
// (or the session ends with the device still attached). Never anything of the bytes: the device (the name and VID:PID the viewer offered it with, the id of the attach) goes into
// Origin, the reason of the end into EndReason, Started/Ended of a "detached" line are the time it was attached, and Origin ends with the bytes that went through.
internal sealed class DeskUsbJournal(Func<DeskLogEntry> template, Action<DeskLogEntry> record)
{
    // Devices a session can ever have offered (the host allows DeskUsbLimits.MaxDevices at once; ids the viewer makes up are capped here as well).
    private const int MaxKnown = 64;

    private readonly ConcurrentDictionary<string, Device> _devices = new(StringComparer.Ordinal);

    // viewer -> host: screen.usb.offer (what the viewer says the device is; only for the journal), screen.usb.data (the bytes).
    public void FromViewer(AgentFrame frame)
    {
        if (Id(frame) is not { } id)
        {
            return;
        }

        if (frame.Op == DeskUsbOps.Offer)
        {
            if (_devices.TryGetValue(id, out var known) && known.Attached is not null)
            {
                // An offer for a device that is attached changes nothing (the host refuses it as busy).
                return;
            }

            if (_devices.Count < MaxKnown || known is not null)
            {
                _devices[id] = new Device(Clean(Text(frame, "name")), Number(frame, "vid"), Number(frame, "pid"));
            }
        }
        else if (frame.Op == DeskUsbOps.Data && _devices.TryGetValue(id, out var device))
        {
            Interlocked.Add(ref device.Bytes, frame.Payload.Length);
        }
    }

    // host -> viewer: screen.usb.state (attached / detached), screen.usb.data (the bytes), screen.usb.detach.
    public void FromHost(AgentFrame frame)
    {
        if (Id(frame) is not { } id)
        {
            return;
        }

        if (frame.Op == DeskUsbOps.Data)
        {
            if (_devices.TryGetValue(id, out var device))
            {
                Interlocked.Add(ref device.Bytes, frame.Payload.Length);
            }

            return;
        }

        if (frame.Op != DeskUsbOps.State)
        {
            return;
        }

        var state = Text(frame, "state");
        if (state == DeskUsbStates.Attached)
        {
            var device = _devices.Count < MaxKnown || _devices.ContainsKey(id) ? _devices.GetOrAdd(id, _ => new Device(Clean(Text(frame, "name")), null, null)) : null;
            if (device is null || device.Attached is not null)
            {
                return;
            }

            device.Attached = DateTimeOffset.UtcNow;
            Write("Desk USB attached", id, device, DeskUsbStates.Attached, null, detached: false);
        }
        else if (state is DeskUsbStates.Detached or DeskUsbStates.Blocked or DeskUsbStates.Denied && _devices.TryGetValue(id, out var device) && device.Attached is not null)
        {
            // Any end of an attached device: detached, or blocked by what the host saw later (a keyboard in a report descriptor) - written with its own reason and time, not as "ended"
            // with the session.
            Detached(id, device, Text(frame, "reason") ?? (state == DeskUsbStates.Detached ? DeskUsbReasons.Ended : state));
        }
    }

    // The session ended: a device the host did not report detached is written as ended.
    public void SessionEnded()
    {
        foreach (var (id, device) in _devices)
        {
            if (device.Attached is not null)
            {
                Detached(id, device, DeskUsbReasons.Ended);
            }
        }
    }

    private void Detached(string id, Device device, string reason)
    {
        Write("Desk USB detached", id, device, DeskUsbStates.Detached, Clean(reason), detached: true);
        device.Attached = null;
        Interlocked.Exchange(ref device.Bytes, 0);
    }

    private void Write(string kind, string id, Device device, string outcome, string? reason, bool detached)
    {
        var entry = template();
        var now = DateTimeOffset.UtcNow;
        entry.Kind = kind;
        entry.Started = detached ? device.Attached ?? now : now;
        entry.Ended = now;
        entry.Outcome = outcome;
        entry.EndReason = reason;
        var what = (device.Name.Length > 0 ? device.Name : "USB") + (device.Vid is { } vid && device.Pid is { } pid ? $" {vid:x4}:{pid:x4}" : "") + " #" + id;
        entry.Origin = detached ? what + $", {Interlocked.Read(ref device.Bytes)} bytes" : what;
        record(entry);
    }

    private static string? Id(AgentFrame frame) => Text(frame, "id") is { } id && id.Length is >= 1 and <= 64 ? Clean(id) : null;

    private static string? Text(AgentFrame frame, string name) => frame.Data?[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static int? Number(AgentFrame frame, string name) => frame.Data?[name] is JsonValue value && value.TryGetValue<int>(out var number) && number is >= 0 and <= 0xFFFF ? number : null;

    private static string Clean(string? text) => DeskSettings.CleanName(text);

    private sealed class Device(string name, int? vid, int? pid)
    {
        public string Name { get; } = name;

        public int? Vid { get; } = vid;

        public int? Pid { get; } = pid;

        public DateTimeOffset? Attached { get; set; }

        public long Bytes;
    }
}
