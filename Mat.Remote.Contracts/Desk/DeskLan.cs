using System.Net;
using System.Net.Sockets;

namespace Mat.Remote.Contracts.Desk;

// Step 15 (docs/thixdesk-plan.md): the direct connection of a session in the local network, for the picture "pyrowave" (DeskApi.PicturePyrowave).
//
// The server only introduces the two ends: their addresses, a port, a one-time token and the fingerprint of a certificate travel as screen.lan.* events over the
// session's ordinary (authenticated, TLS) path. Then one end connects to the other: TCP, TLS 1.3 with the listener's self-signed certificate pinned by its SHA-256,
// the dialer proves itself with the listener's token. Both ends may listen and both may dial; the first connection that stands wins, the other is closed. A host that
// cannot open a port without asking its person (QuickDesk: the firewall would ask) only dials.
//
// On the direct connection: messages as a 4-byte big-endian length and an AgentWire message (DeskLanLimits.MaxMessageBytes). First the dialer's "lan.hello"
// { session, token }, then the listener's "lan.welcome" { session }; after that only the events below, each with its "session". Everything else of the session stays
// on the server's path (handshake, mode, clipboard, files, sound, USB, the end of the session) - the server keeps its say and its journal.
//   host -> viewer: "screen.video" with "picture": "pyrowave" (DeskLanOps.DirectFromHost)
//   viewer -> host: "screen.ack", "screen.key", "screen.input" (DeskLanOps.DirectFromViewer) - the host holds them to the session's mode as if the server had sent them.
// Each end drops anything else. A picture "pyrowave" is never sent over the server: a host whose direct connection ended drops it and goes back to the picture of the
// session (screen.monitor says which).
public static class DeskLanOps
{
    // viewer -> host (server): the viewer wants the direct connection - DeskLanRequest.
    public const string Request = "screen.lan.request";

    // host -> viewer (server): where the host listens - DeskLanOffer (Listen null: the host only dials).
    public const string Offer = "screen.lan.offer";

    // host -> viewer (server): how the direct connection stands - DeskLanState.
    public const string State = "screen.lan.state";

    // viewer -> host (server): back to the server's path (the viewer switched it off in the running session); the host answers State "ended" / "viewer".
    public const string Stop = "screen.lan.stop";

    // Inside the host only: the layer that holds the direct connection (Matgate.Agent.Desk.DeskLanPlugin) switches the screen session's picture { on, quality }. Never
    // from a viewer or a server - that layer drops it when it comes from outside.
    public const string Use = "screen.lan.use";

    // On the direct connection only.
    public const string Hello = "lan.hello";
    public const string Welcome = "lan.welcome";

    public static bool IsLan(string? op) => op is Request or Offer or State or Stop;

    // What travels on the direct connection, per direction.
    public static bool DirectFromHost(string? op) => op is "screen.video";

    public static bool DirectFromViewer(string? op) => op is "screen.ack" or "screen.key" or "screen.input";
}

// One end that listens: its addresses in the local network (IPv4 literals), its port, the token the other end must bring, and the SHA-256 of its certificate (hex).
public sealed record DeskLanEndpoint(IReadOnlyList<string> Addresses, int Port, string Token, string Certificate)
{
    // Null when the endpoint is usable, else why not. Only private addresses: a direct connection never leaves the local network.
    public string? Problem()
    {
        if (Addresses is null || Addresses.Count is 0 or > DeskLanLimits.MaxAddresses || Addresses.Any(address => !DeskLanAddresses.IsLocal(address)))
        {
            return "addresses";
        }

        if (Port is < 1 or > 65535)
        {
            return "port";
        }

        if (Token is null || Token.Length is < 32 or > 128)
        {
            return "token";
        }

        if (Certificate is null || Certificate.Length != 64 || !Certificate.All(Uri.IsHexDigit))
        {
            return "certificate";
        }

        return null;
    }
}

// screen.lan.request: Listen = where the viewer listens (null: it only dials). Quality: "auto" | "high" | "balanced" | "low" - how many bits a second the picture may take.
public sealed record DeskLanRequest(string Session, DeskLanEndpoint? Listen = null, string? Quality = null);

// screen.lan.offer
public sealed record DeskLanOffer(string Session, DeskLanEndpoint? Listen);

// screen.lan.state: State one of DeskLanStates, Reason one of DeskLanReasons (for "ended" and "unavailable").
public sealed record DeskLanState(string Session, string State, string? Reason = null);

public static class DeskLanStates
{
    // The host is setting up (listening and/or dialing).
    public const string Connecting = "connecting";

    // The direct connection stands; the picture is "pyrowave" now.
    public const string Direct = "direct";

    // It ended; the session goes on over the server with the picture screen.monitor names.
    public const string Ended = "ended";

    // This host cannot do it for this session; the viewer does not ask again in this session.
    public const string Unavailable = "unavailable";
}

public static class DeskLanReasons
{
    public const string Codec = "codec";             // PyroWave does not run here (no Vulkan / Metal GPU, no graphics card, no library)
    public const string Platform = "platform";       // this system has no PyroWave build (an Intel Mac)
    public const string NoAddress = "no_address";    // no address in a private network
    public const string Unreachable = "unreachable"; // neither end reached the other in time (another network, a firewall)
    public const string Anonymous = "anonymous";     // never for an anonymous viewer
    public const string Off = "off";                 // switched off at the host
    public const string Viewer = "viewer";           // the viewer stopped it (screen.lan.stop)
    public const string Lost = "lost";               // the connection broke
    public const string Busy = "busy";               // another session of this host already runs directly
    public const string BadRequest = "bad_request";  // the request did not fit the rules (DeskLanEndpoint.Problem)
}

public static class DeskLanLimits
{
    public const int MaxAddresses = 8;

    // One message on the direct connection: a picture of PyroWave is at most PyrowaveMaxPicture.
    public const int MaxMessageBytes = 16 * 1024 * 1024;

    // A 4K picture at about one byte a pixel; the encoder keeps below it.
    public const int PyrowaveMaxPicture = 8 * 1024 * 1024;

    // How long the two ends try to reach each other after the request.
    public static readonly TimeSpan ConnectTime = TimeSpan.FromSeconds(6);

    // One attempt to one address.
    public static readonly TimeSpan DialTime = TimeSpan.FromSeconds(2);

    // Bits a second for the picture per quality: what the codec needs for sharp text at 60 pictures a second on 1080p, less where asked.
    public static long BitsPerSecond(string? quality) => quality switch
    {
        "low" => 100_000_000,
        "balanced" or "medium" => 200_000_000,
        _ => 400_000_000,
    };
}

// Which addresses count as the local network: the private IPv4 ranges (10/8, 172.16/12, 192.168/16). Not loopback, not link-local, not 100.64/10 (carrier NAT and
// overlay networks such as Tailscale, which may well cross the internet), not IPv6 for now.
public static class DeskLanAddresses
{
    // Tests only: 127.0.0.1 counts as well (a test cannot listen on the local network without the firewall asking).
    public static bool AllowLoopback { get; set; }

    public static bool IsLocal(string? text) => IPAddress.TryParse(text, out var address) && IsLocal(address) && address.ToString() == text;

    public static bool IsLocal(IPAddress address) => (AllowLoopback && IPAddress.IsLoopback(address)) || IsPrivate(address);

    // The private IPv4 ranges themselves, whatever AllowLoopback says.
    public static bool IsPrivate(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }

        var bytes = address.GetAddressBytes();
        return bytes[0] == 10
            || (bytes[0] == 172 && bytes[1] is >= 16 and <= 31)
            || (bytes[0] == 192 && bytes[1] == 168);
    }
}
