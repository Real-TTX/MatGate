using System.Buffers;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Mat.Remote.Contracts.Desk;

namespace Matgate.Agent.Desk;

// A USB device of the viewer at this PC, as the window and the tray show it ("USB: <Name> von <Viewer>"). State: DeskUsbStates.Asked, Installing or Attached.
public sealed record DeskUsbDevice(string Session, string Id, string Name, string Viewer, int Vid, int Pid, string State, DateTimeOffset Since);

// Step 14 B, the host's side of USB redirection (docs/thixdesk-plan.md): the viewer offers one of its devices (screen.usb.offer), the person at the PC is asked (ConfirmUsb, default no), and
// after their yes the virtual host controller (IUsbAttacher, usbip-win2 on Windows) imports the device from a loopback port of this program - one TcpListener on 127.0.0.1 per device that takes
// exactly one connection. The bytes between that connection and the viewer go as screen.usb.data of the session, in order (seq), at most Window bytes unacknowledged per direction
// (screen.usb.ack), through the same sender as the session's screen. UsbIpFilter reads them on the way: what the device really is decides (a keyboard, mouse, hub, an isochronous device is
// detached, whatever the offer said).
//
// The caller (DeskGate, DeskDeviceUsbPlugin) says whether the session may use USB at all (only an accepted session in control, never anonymous, the person's switch DeskPolicy.Usb): what it
// refuses comes in as `refusal`. This class keeps the rest: at most DeskUsbLimits.MaxDevices per session, ids of 8-32 [A-Za-z0-9-], one open question at a time (Busy), no more offers after
// MaxRefusals no's or unanswered questions in a session (Limit), the platform and the driver. While a question is open (Asking, also while the driver is installed) the caller holds the
// viewer's input back - the viewer must not click "Zulassen" himself. Every end detaches: EndSessionAsync (the session ended, control was taken back), EndConnection (the connection is gone),
// EndAllAsync (USB switched off, the program stops), DetachAsync (the person's "Trennen"), and the viewer's own screen.usb.detach. An end tells the viewer at once; the controller is unplugged
// in the background (usbip.exe may take its time), WhenDetachedAsync waits for that.
public sealed partial class DeskUsb
{
    // No's (or questions nobody answered) in one session after which its offers are refused (DeskUsbReasons.Limit).
    public const int MaxRefusals = 2;

    // Connections to a device's loopback bridge that are not the controller's (PeerCheck) after which the device ends (detached/error).
    public const int MaxPeerRejections = 5;

    private readonly object _gate = new();
    private readonly Dictionary<(string Session, string Id), Link> _links = [];
    private readonly Dictionary<string, int> _refusals = new(StringComparer.Ordinal);
    private readonly HashSet<Task> _detaching = [];
    private readonly IUsbAttacher? _attacher;
    private readonly Func<DeskUsbRequest, CancellationToken, Task<bool>>? _confirm;
    private readonly Action<DeskNotice> _notice;
    private readonly Action<string>? _log;

    public DeskUsb(IUsbAttacher? attacher, Func<DeskUsbRequest, CancellationToken, Task<bool>>? confirm, Action<DeskNotice>? notice = null, Action<string>? log = null)
    {
        _attacher = attacher;
        _confirm = confirm;
        _notice = notice ?? (_ => { });
        _log = log;
    }

    // How long the person has to answer (DeskUsbLimits.AnswerTime), how long the controller may take to import the device, how large one data frame is at most (≤ DeskUsbLimits.MaxChunk; smaller
    // than that so that a picture of the screen does not wait long behind it) and the window per direction.
    public TimeSpan AnswerTime { get; init; } = DeskUsbLimits.AnswerTime;

    public TimeSpan AttachTime { get; init; } = TimeSpan.FromSeconds(60);

    public int ChunkBytes { get; init; } = 64 * 1024;

    public int Window { get; init; } = DeskUsbLimits.Window;

    // Who may connect to the loopback bridge: on Windows only the controller's kernel-mode socket (WindowsKernelPeerCheck), elsewhere anyone. Tests with a fake controller take anyone.
    public ILoopbackPeerCheck PeerCheck { get; init; } = LoopbackPeerCheck.ForThisSystem;

    // Asked again after the person's yes: the session may still use USB (null) or why not any more (a DeskUsbReasons word). The gate sets it.
    public Func<string, string?>? StillAllowed { get; set; }

    // A device came, changed its state or went, a question opened or closed (any thread): the window and the tray show Devices, the gate holds the input while Asking.
    public event Action? Changed;

    // A question about a device is open (asked, or the driver is installed after the yes): the viewer's input must not reach the machine meanwhile.
    public bool Asking
    {
        get
        {
            lock (_gate)
            {
                return _links.Values.Any(link => link.Question);
            }
        }
    }

    // The program can take USB devices: it asks the person (ConfirmUsb), the system can attach, the driver is there or can be installed. The host says "usb" in its hello only then.
    public bool Offered => _confirm is not null && _attacher is { Platform: true } attacher && (attacher.Available || attacher.CanInstall);

    public IReadOnlyList<DeskUsbDevice> Devices
    {
        get
        {
            lock (_gate)
            {
                return [.. _links.Values.Select(link => new DeskUsbDevice(link.Session, link.Id, link.Name, link.Viewer, link.Vid, link.Pid, link.State, link.Since))];
            }
        }
    }

    // What DeskSessionFeatures says about USB for a session: whether the viewer may offer devices, and the word for why not - or DeskUsbReasons.Installable (yes, after the driver is installed).
    public (bool Usb, string? Reason) Feature(string? refusal)
    {
        if (_confirm is null)
        {
            return (false, DeskUsbReasons.Off);
        }

        if (_attacher is not { Platform: true } attacher)
        {
            return (false, DeskUsbReasons.Platform);
        }

        if (refusal is not null)
        {
            return (false, refusal);
        }

        if (!attacher.Available)
        {
            return attacher.CanInstall ? (true, DeskUsbReasons.Installable) : (false, DeskUsbReasons.NoDriver);
        }

        return (true, null);
    }

    public static bool IsValidId(string? id) => id is { Length: >= 8 and <= 32 } && IdPattern().IsMatch(id);

    // A USB/IP bus id as usbipd gives it ("3-2", "1-4.1").
    public static bool IsValidBusId(string? busId) => busId is { Length: >= 3 and <= 31 } && BusIdPattern().IsMatch(busId);

    [GeneratedRegex("^[A-Za-z0-9-]+$")]
    private static partial Regex IdPattern();

    [GeneratedRegex(@"^[0-9]{1,3}-[0-9]{1,3}(\.[0-9]{1,3}){0,6}$")]
    private static partial Regex BusIdPattern();

    // ---- what the viewer sends (the caller has checked that it came for the session on its own connection)

    public async Task EventAsync(AgentFrame frame, string session, string viewer, Func<AgentFrame, Task> send, string? refusal)
    {
        switch (frame.Op)
        {
            case DeskUsbOps.Offer:
                await OfferAsync(frame, session, viewer, send, refusal);
                break;
            case DeskUsbOps.Data:
                await DataAsync(frame, session, send);
                break;
            case DeskUsbOps.Ack:
                await AckAsync(frame, session, send);
                break;
            case DeskUsbOps.Detach:
                if (Find(session, frame.Text("id"), send) is { } link)
                {
                    await EndAsync(link, DeskUsbStates.Detached, DeskUsbReasons.Viewer);
                }

                break;
        }
    }

    private async Task OfferAsync(AgentFrame frame, string session, string viewer, Func<AgentFrame, Task> send, string? refusal)
    {
        var id = frame.Text("id");
        if (id is not { Length: > 0 and <= 64 } || id.Any(character => char.IsControl(character)))
        {
            // Not even an id to answer to.
            return;
        }

        DeskUsbOffer? offer = null;
        try
        {
            offer = frame.Data?.Deserialize<DeskUsbOffer>(DeskApi.Json);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException or NotSupportedException)
        {
        }

        var reason = refusal
            ?? (_confirm is null ? DeskUsbReasons.Off : null)
            ?? (_attacher is not { Platform: true } ? DeskUsbReasons.Platform : null)
            ?? (offer is null || !IsValidId(id) || !IsValidBusId(offer.BusId) || offer.Vid is < 0 or > 0xFFFF || offer.Pid is < 0 or > 0xFFFF ? DeskUsbReasons.BadOffer : null)
            ?? (!_attacher!.Available && !_attacher.CanInstall ? DeskUsbReasons.NoDriver : null);
        var name = DeskPermanentHost.Clean(offer?.Name, "USB");
        Link? link = null;
        if (reason is null)
        {
            lock (_gate)
            {
                if (_links.ContainsKey((session, id)))
                {
                    reason = DeskUsbReasons.Busy;
                }
                else if (_refusals.GetValueOrDefault(session) >= MaxRefusals)
                {
                    // The person said no (or nothing) often enough: no more questions in this session.
                    reason = DeskUsbReasons.Limit;
                }
                else if (_links.Values.Any(open => open.Question))
                {
                    // One question at a time.
                    reason = DeskUsbReasons.Busy;
                }
                else if (_links.Keys.Count(key => key.Session == session) >= DeskUsbLimits.MaxDevices)
                {
                    reason = DeskUsbReasons.Limit;
                }
                else
                {
                    link = new Link(session, id, name, DeskPermanentHost.Clean(viewer, "?"), offer!.BusId, offer.Vid, offer.Pid, offer.Class, send);
                    _links[(session, id)] = link;
                }
            }
        }

        if (link is null)
        {
            _log?.Invoke($"Desk USB offer {offer?.Vid ?? 0:x4}:{offer?.Pid ?? 0:x4} refused: {reason}.");
            _notice(new DeskNotice(DeskNoticeKind.UsbRefused, name));
            await SendQuietAsync(send, State(session, id, DeskUsbStates.Blocked, reason, name));
            return;
        }

        Changed?.Invoke();
        _notice(new DeskNotice(DeskNoticeKind.UsbAsked, name));
        await SendQuietAsync(send, State(session, id, DeskUsbStates.Asked, null, name));
        _ = Task.Run(() => RunAsync(link), CancellationToken.None);
    }

    private async Task DataAsync(AgentFrame frame, string session, Func<AgentFrame, Task> send)
    {
        if (Find(session, frame.Text("id"), send) is not { } link)
        {
            return;
        }

        var payload = frame.Payload;
        bool fits;
        lock (link)
        {
            fits = link.Stream is not null && frame.Long("seq", -1) == link.FromViewerSeq && payload.Length is > 0 and <= DeskUsbLimits.MaxChunk
                && link.FromViewerUnacked + payload.Length <= Window;
            if (fits)
            {
                link.FromViewerSeq++;
                link.FromViewerUnacked += payload.Length;
            }
        }

        if (!fits || !link.ToHost.Writer.TryWrite(payload.ToArray()))
        {
            // Out of order, too large, beyond the window, or before the controller asked for anything: the stream cannot be trusted any more.
            _log?.Invoke($"Desk USB {link.Id}: the viewer's data broke the rules (order, size or window).");
            await EndAsync(link, DeskUsbStates.Detached, DeskUsbReasons.Error);
        }
    }

    private async Task AckAsync(AgentFrame frame, string session, Func<AgentFrame, Task> send)
    {
        if (Find(session, frame.Text("id"), send) is not { } link)
        {
            return;
        }

        var bytes = frame.Long("bytes");
        bool fits;
        lock (link)
        {
            fits = bytes > 0 && bytes <= link.ToViewerInFlight;
            if (fits)
            {
                link.ToViewerInFlight -= bytes;
            }
        }

        if (!fits)
        {
            await EndAsync(link, DeskUsbStates.Detached, DeskUsbReasons.Error);
            return;
        }

        link.WindowOpened.Release();
    }

    private Link? Find(string session, string? id, Func<AgentFrame, Task> send)
    {
        lock (_gate)
        {
            return id is not null && _links.TryGetValue((session, id), out var link) && Equals(link.Send, send) ? link : null;
        }
    }

    // ---- ends

    // The person's "Trennen" in the window or the tray.
    public async Task<bool> DetachAsync(string id, string? session = null)
    {
        List<Link> found;
        lock (_gate)
        {
            found = [.. _links.Values.Where(link => link.Id == id && (session is null || link.Session == session))];
        }

        foreach (var link in found)
        {
            await EndAsync(link, DeskUsbStates.Detached, DeskUsbReasons.Customer);
        }

        return found.Count > 0;
    }

    // The session ended (DeskUsbReasons.Ended), control was taken back (ViewOnly), ...: every device of it goes.
    public Task EndSessionAsync(string session, string reason, string state = DeskUsbStates.Detached)
    {
        if (reason == DeskUsbReasons.Ended)
        {
            lock (_gate)
            {
                _refusals.Remove(session);
            }
        }

        return EndWhereAsync(link => link.Session == session, state, reason);
    }

    // Every device (USB switched off: Off; the program stops: Ended).
    public Task EndAllAsync(string reason, string state = DeskUsbStates.Detached) => EndWhereAsync(_ => true, state, reason);

    // The controller has let go of every device that ended so far (the program waits for this before it stops).
    public Task WhenDetachedAsync()
    {
        lock (_detaching)
        {
            return Task.WhenAll([.. _detaching]);
        }
    }

    // The connection is gone: the devices whose session came on it go (nothing can be told any more).
    public void EndConnection(Func<AgentFrame, Task> send) => _ = EndWhereAsync(link => Equals(link.Send, send), DeskUsbStates.Detached, DeskUsbReasons.Ended);

    private async Task EndWhereAsync(Func<Link, bool> which, string state, string reason)
    {
        List<Link> found;
        lock (_gate)
        {
            found = [.. _links.Values.Where(which)];
        }

        await Task.WhenAll(found.Select(link => EndAsync(link, state, reason)));
    }

    // ---- one device

    private sealed class Link(string session, string id, string name, string viewer, string busId, int vid, int pid, int cls, Func<AgentFrame, Task> send)
    {
        public string Session { get; } = session;

        public string Id { get; } = id;

        public string Name { get; } = name;

        public string Viewer { get; } = viewer;

        public string BusId { get; } = busId;

        public int Vid { get; } = vid;

        public int Pid { get; } = pid;

        public int Class { get; } = cls;

        public Func<AgentFrame, Task> Send { get; } = send;

        public DateTimeOffset Since { get; } = DateTimeOffset.UtcNow;

        public CancellationTokenSource Stop { get; } = new();

        // The filter knows the class of the offer: HID in a device not offered as HID is blocked (the question said nothing of input).
        public UsbIpFilter Filter { get; } = new(cls);

        public Channel<byte[]> ToHost { get; } = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });

        public SemaphoreSlim WindowOpened { get; } = new(0);

        public volatile string State = DeskUsbStates.Asked;

        // The question is open (or the driver is being installed after the yes).
        public volatile bool Question = true;

        public int Ended;

        public TcpListener? Listener;

        public TcpClient? Client;

        public NetworkStream? Stream;

        public int TcpPort;

        public bool AttachStarted;

        public int? Port;

        public bool WasAttached;

        // Flow (under lock(link)).
        public long ToViewerInFlight;

        public long ToViewerSeq;

        public long FromViewerSeq;

        public long FromViewerUnacked;

        public long BytesIn;

        public long BytesOut;
    }

    private async Task RunAsync(Link link)
    {
        var stop = link.Stop.Token;
        try
        {
            var installs = !_attacher!.Available;
            var request = new DeskUsbRequest(link.Session, link.Id, link.Viewer, link.Name, link.Vid, link.Pid, DeskUsbClasses.Kind(link.Class), link.Class == DeskUsbClasses.Hid, installs);
            bool yes;
            using (var answer = CancellationTokenSource.CreateLinkedTokenSource(stop))
            {
                answer.CancelAfter(AnswerTime);
                try
                {
                    yes = await _confirm!(request, answer.Token).WaitAsync(answer.Token);
                }
                catch (OperationCanceledException) when (!stop.IsCancellationRequested)
                {
                    CountRefusal(link.Session);
                    await EndAsync(link, DeskUsbStates.Detached, DeskUsbReasons.Timeout);
                    return;
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    // A dialog that broke is a no.
                    _log?.Invoke("Desk USB: the question failed: " + exception.Message);
                    yes = false;
                }
            }

            if (!yes)
            {
                if (!stop.IsCancellationRequested)
                {
                    CountRefusal(link.Session);
                }

                await EndAsync(link, DeskUsbStates.Denied, null);
                return;
            }

            if (StillAllowed?.Invoke(link.Session) is { } refusal)
            {
                await EndAsync(link, DeskUsbStates.Blocked, refusal);
                return;
            }

            if (_attacher.Available)
            {
                // Answered: the viewer's input may reach the machine again.
                AnswerClosed(link);
            }
            else
            {
                await SetStateAsync(link, DeskUsbStates.Installing);
                bool installed;
                try
                {
                    installed = _attacher.CanInstall && await _attacher.InstallAsync(stop);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    _log?.Invoke("Desk USB: the driver could not be installed: " + exception.Message);
                    installed = false;
                }

                if (!installed || !_attacher.Available)
                {
                    await EndAsync(link, DeskUsbStates.Blocked, DeskUsbReasons.NoDriver);
                    return;
                }

                AnswerClosed(link);
            }

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start(1);
            lock (link)
            {
                link.Listener = listener;
                link.TcpPort = ((IPEndPoint)listener.LocalEndpoint).Port;
                link.AttachStarted = true;
            }

            if (Volatile.Read(ref link.Ended) != 0)
            {
                listener.Stop();
                return;
            }

            _ = AcceptAsync(link, listener);
            int port;
            try
            {
                using var attach = CancellationTokenSource.CreateLinkedTokenSource(stop);
                attach.CancelAfter(AttachTime);
                port = await _attacher.AttachAsync(link.TcpPort, link.BusId, attach.Token);
            }
            catch (Exception exception) when (exception is UsbAttachException or OperationCanceledException or IOException or InvalidOperationException
                or System.ComponentModel.Win32Exception)
            {
                if (Volatile.Read(ref link.Ended) == 0)
                {
                    _log?.Invoke($"Desk USB {link.Id}: the controller did not attach it: {exception.Message}");
                    await EndAsync(link, DeskUsbStates.Detached, DeskUsbReasons.Error);
                }

                return;
            }

            bool ended;
            lock (link)
            {
                link.Port = port;
                ended = link.Ended != 0;
                if (!ended)
                {
                    link.WasAttached = true;
                    link.State = DeskUsbStates.Attached;
                }
            }

            if (ended)
            {
                // It ended while the controller was attaching: the end did not know the port yet.
                await _attacher.DetachAsync(port, link.TcpPort, link.BusId);
                return;
            }

            _log?.Invoke($"Desk USB attached: {link.Vid:x4}:{link.Pid:x4} \"{link.Name}\" from {link.Viewer}.");
            Changed?.Invoke();
            _notice(new DeskNotice(DeskNoticeKind.UsbAttached, link.Name));
            await SendQuietAsync(link.Send, State(link.Session, link.Id, DeskUsbStates.Attached, null, link.Name));
        }
        catch (Exception exception)
        {
            // Whatever went wrong (a socket, the driver, a callback of the program): the device ends as an error - it never hangs in "asked" or "installing".
            if (Volatile.Read(ref link.Ended) == 0)
            {
                _log?.Invoke($"Desk USB {link.Id}: {exception.GetType().Name}: {exception.Message}");
                await EndAsync(link, DeskUsbStates.Detached, DeskUsbReasons.Error);
            }
        }
    }

    // The question about this device is over (after the yes, and after the driver was installed).
    private void AnswerClosed(Link link)
    {
        if (link.Question)
        {
            link.Question = false;
            Changed?.Invoke();
        }
    }

    private void CountRefusal(string session)
    {
        lock (_gate)
        {
            if (_refusals.Count >= 256 && !_refusals.ContainsKey(session))
            {
                // Sessions that never ended properly: their counts go rather than grow for ever.
                _refusals.Clear();
            }

            _refusals[session] = _refusals.GetValueOrDefault(session) + 1;
        }
    }

    // The controller's one connection: from then on nothing else is taken on the port. A connection PeerCheck does not take (another program of this PC was quicker) is closed and the bridge
    // listens on - until AttachTime is over or MaxPeerRejections such connections came, then the device ends (detached/error).
    private async Task AcceptAsync(Link link, TcpListener listener)
    {
        TcpClient client;
        var rejections = 0;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(link.Stop.Token);
        deadline.CancelAfter(AttachTime);
        try
        {
            while (true)
            {
                client = await listener.AcceptTcpClientAsync(deadline.Token);
                if (IsController(link, client))
                {
                    break;
                }

                client.Dispose();
                if (++rejections >= MaxPeerRejections)
                {
                    listener.Stop();
                    _log?.Invoke($"Desk USB {link.Id}: {rejections} connections to the bridge were not the controller's - the device ends.");
                    if (Volatile.Read(ref link.Ended) == 0)
                    {
                        await EndAsync(link, DeskUsbStates.Detached, DeskUsbReasons.Error);
                    }

                    return;
                }
            }
        }
        catch (Exception exception) when (exception is SocketException or ObjectDisposedException or OperationCanceledException or InvalidOperationException)
        {
            return;
        }
        finally
        {
            listener.Stop();
        }

        client.NoDelay = true;
        lock (link)
        {
            if (link.Ended != 0)
            {
                client.Dispose();
                return;
            }

            link.Client = client;
            link.Stream = client.GetStream();
        }

        _ = Task.Run(() => HostToViewerAsync(link), CancellationToken.None);
        _ = Task.Run(() => ViewerToHostAsync(link), CancellationToken.None);
    }

    // PeerCheck for one accepted connection; a check that throws counts as a no.
    private bool IsController(Link link, TcpClient client)
    {
        IPEndPoint? remote = null;
        try
        {
            remote = (IPEndPoint)client.Client.RemoteEndPoint!;
            var local = (IPEndPoint)client.Client.LocalEndPoint!;
            if (PeerCheck.IsController(remote, local))
            {
                return true;
            }

            _log?.Invoke($"Desk USB {link.Id}: a connection to the bridge from {remote} is not the controller's - closed.");
            return false;
        }
        catch (Exception exception)
        {
            _log?.Invoke($"Desk USB {link.Id}: the connection from {remote?.ToString() ?? "?"} could not be checked ({exception.GetType().Name}: {exception.Message}) - closed.");
            return false;
        }
    }

    // What the controller sends (OP_REQ_IMPORT, CMD_SUBMIT, CMD_UNLINK) goes to the viewer, within the window.
    private async Task HostToViewerAsync(Link link)
    {
        var stop = link.Stop.Token;
        var buffer = new byte[64 * 1024];
        var forward = new ArrayBufferWriter<byte>();
        try
        {
            while (true)
            {
                var read = await link.Stream!.ReadAsync(buffer, stop);
                if (read == 0)
                {
                    // The controller let go of the device (somebody at this PC detached it in Windows, or the driver gave up).
                    await EndAsync(link, DeskUsbStates.Detached, DeskUsbReasons.Customer);
                    return;
                }

                forward.Clear();
                var verdict = link.Filter.FromHost(buffer.AsSpan(0, read), forward);
                if (!verdict.IsGo)
                {
                    await EndForAsync(link, verdict);
                    return;
                }

                for (var offset = 0; offset < forward.WrittenCount; offset += ChunkBytes)
                {
                    var chunk = forward.WrittenMemory.Slice(offset, Math.Min(ChunkBytes, forward.WrittenCount - offset)).ToArray();
                    long seq;
                    while (true)
                    {
                        lock (link)
                        {
                            if (link.ToViewerInFlight + chunk.Length <= Window)
                            {
                                link.ToViewerInFlight += chunk.Length;
                                seq = link.ToViewerSeq++;
                                link.BytesOut += chunk.Length;
                                break;
                            }
                        }

                        await link.WindowOpened.WaitAsync(stop);
                    }

                    await link.Send(new AgentFrame
                    {
                        Kind = "evt",
                        Op = DeskUsbOps.Data,
                        Data = new JsonObject { ["session"] = link.Session, ["id"] = link.Id, ["seq"] = seq },
                        Payload = chunk,
                    });
                }
            }
        }
        catch (Exception exception) when (exception is IOException or SocketException or ObjectDisposedException or OperationCanceledException or InvalidOperationException
            or System.Net.WebSockets.WebSocketException)
        {
            if (Volatile.Read(ref link.Ended) == 0)
            {
                await EndAsync(link, DeskUsbStates.Detached, DeskUsbReasons.Error);
            }
        }
    }

    // What the viewer's server sends (OP_REP_IMPORT, RET_SUBMIT, RET_UNLINK) goes to the controller once the filter let it through, and is acknowledged once it is written.
    private async Task ViewerToHostAsync(Link link)
    {
        var stop = link.Stop.Token;
        var forward = new ArrayBufferWriter<byte>();
        try
        {
            await foreach (var payload in link.ToHost.Reader.ReadAllAsync(stop))
            {
                forward.Clear();
                var verdict = link.Filter.FromViewer(payload, forward);
                if (!verdict.IsGo)
                {
                    await EndForAsync(link, verdict);
                    return;
                }

                if (forward.WrittenCount > 0)
                {
                    await link.Stream!.WriteAsync(forward.WrittenMemory, stop);
                }

                lock (link)
                {
                    link.FromViewerUnacked -= payload.Length;
                    link.BytesIn += payload.Length;
                }

                await link.Send(new AgentFrame
                {
                    Kind = "evt",
                    Op = DeskUsbOps.Ack,
                    Data = new JsonObject { ["session"] = link.Session, ["id"] = link.Id, ["bytes"] = (long)payload.Length },
                });
            }
        }
        catch (Exception exception) when (exception is IOException or SocketException or ObjectDisposedException or OperationCanceledException or InvalidOperationException
            or System.Net.WebSockets.WebSocketException)
        {
            if (Volatile.Read(ref link.Ended) == 0)
            {
                await EndAsync(link, DeskUsbStates.Detached, DeskUsbReasons.Error);
            }
        }
    }

    private Task EndForAsync(Link link, UsbIpVerdict verdict)
    {
        if (verdict.Kind == UsbIpVerdictKind.Blocked)
        {
            var device = link.Filter.Device;
            _log?.Invoke($"Desk USB {link.Id}: blocked ({verdict.Reason}) - the device is {device?.Vid ?? link.Vid:x4}:{device?.Pid ?? link.Pid:x4}, class {device?.DeviceClass ?? -1}.");
            return EndAsync(link, DeskUsbStates.Blocked, verdict.Reason);
        }

        _log?.Invoke($"Desk USB {link.Id}: the USB/IP stream is broken: {verdict.Reason}");
        return EndAsync(link, DeskUsbStates.Detached, DeskUsbReasons.Error);
    }

    private async Task SetStateAsync(Link link, string state)
    {
        link.State = state;
        Changed?.Invoke();
        await SendQuietAsync(link.Send, State(link.Session, link.Id, state, null, link.Name));
    }

    // The one way a device ends: the bridge stops, the viewer is told the state and the person is told - at once, so that the caller's ordered event loop never waits for the driver -, then,
    // in the background, the controller unplugs it (before the connection closes, so that it does not try to reconnect) and stops every attempt to reach the port.
    private async Task EndAsync(Link link, string state, string? reason)
    {
        if (Interlocked.Exchange(ref link.Ended, 1) != 0)
        {
            return;
        }

        lock (_gate)
        {
            if (_links.TryGetValue((link.Session, link.Id), out var known) && ReferenceEquals(known, link))
            {
                _links.Remove((link.Session, link.Id));
            }
        }

        link.Stop.Cancel();
        link.ToHost.Writer.TryComplete();
        int? port;
        bool attachStarted, wasAttached;
        lock (link)
        {
            port = link.Port;
            attachStarted = link.AttachStarted;
            wasAttached = link.WasAttached;
        }

        try
        {
            // No further connection to the port (the one the controller made stays until it is unplugged).
            link.Listener?.Stop();
        }
        catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
        {
        }

        if (wasAttached)
        {
            _log?.Invoke($"Desk USB detached: {link.Vid:x4}:{link.Pid:x4} \"{link.Name}\" ({reason}), {link.BytesIn} bytes in, {link.BytesOut} bytes out, {(DateTimeOffset.UtcNow - link.Since).TotalSeconds:0} s.");
        }

        _notice(new DeskNotice(wasAttached ? DeskNoticeKind.UsbDetached : DeskNoticeKind.UsbRefused, link.Name));
        Changed?.Invoke();
        link.WindowOpened.Release();
        var unplug = Task.Run(() => UnplugAsync(link, port, attachStarted), CancellationToken.None);
        lock (_detaching)
        {
            _detaching.Add(unplug);
        }

        _ = unplug.ContinueWith(
            done =>
            {
                lock (_detaching)
                {
                    _detaching.Remove(done);
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        await SendQuietAsync(link.Send, State(link.Session, link.Id, state, reason, link.Name));
    }

    // The controller lets go of the device (usbip.exe detach, then the connection closes, then no more attempts). Never throws: a failure is written down.
    private async Task UnplugAsync(Link link, int? port, bool attachStarted)
    {
        try
        {
            if (port is not null && _attacher is not null)
            {
                await _attacher.DetachAsync(port, link.TcpPort, link.BusId);
            }

            CloseConnection(link);
            if (port is null && attachStarted && _attacher is not null)
            {
                // The import never finished: no port to unplug, but the controller must not try again.
                await _attacher.DetachAsync(null, link.TcpPort, link.BusId);
            }
        }
        catch (Exception exception)
        {
            _log?.Invoke($"Desk USB {link.Id}: the controller did not let go of it: {exception.GetType().Name}: {exception.Message}");
        }
        finally
        {
            CloseConnection(link);
        }
    }

    private static void CloseConnection(Link link)
    {
        try
        {
            link.Client?.Dispose();
        }
        catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
        {
        }
    }

    private static AgentFrame State(string session, string id, string state, string? reason, string? name) => new()
    {
        Kind = "evt",
        Op = DeskUsbOps.State,
        Data = JsonSerializer.SerializeToNode(new DeskUsbState(session, id, state, reason, name), DeskApi.Json)!.AsObject(),
    };

    private static async Task SendQuietAsync(Func<AgentFrame, Task> send, AgentFrame frame)
    {
        try
        {
            await send(frame);
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.Net.WebSockets.WebSocketException or ObjectDisposedException or OperationCanceledException or IOException)
        {
            // The connection is gone.
        }
    }
}
