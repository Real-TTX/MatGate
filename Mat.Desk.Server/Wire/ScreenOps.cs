using System.Text.RegularExpressions;
using Mat.Remote.Contracts.Desk;

namespace Matgate.Agent;

// Which events of a screen viewer (the browser, ThixDesk) the gateway passes on to the machine, and which it drops. One list for the
// agent screen in the browser (EndpointMapping.AgentScreen) and for the desk screen (DeskRelay), so they cannot drift apart.
public static class ScreenOps
{
    // What a viewer may call its screen session (the id travels in the address and in every frame).
    public static readonly Regex SessionIdPattern = new("^[A-Za-z0-9-]{8,64}$", RegexOptions.Compiled);

    private static readonly HashSet<string> FromViewer =
    [
        "screen.input", "screen.ack", "screen.key", "screen.config", "screen.audio", "screen.sas", "screen.auth",
        "screen.clip.set", "screen.clip.begin", "screen.clip.chunk", "screen.clip.end",
        "screen.windows", "screen.window",
        // The viewer's game controllers and microphone, for a machine that can take them.
        "screen.pad", "screen.mic",
        // Step 14 B: the viewer's USB devices (DeskUsbOps.FromViewer) - never when watching; the desk relay drops them for an anonymous viewer and when the server's
        // "USB-Weiterleitung" is off (UsbAllowed).
        DeskUsbOps.Offer, DeskUsbOps.Data, DeskUsbOps.Ack, DeskUsbOps.Detach,
        // Step 15: the direct connection in the local network (DeskLanOps) - also when watching (the host holds the direct path to the mode as well); never for an anonymous
        // viewer (LanAllowed).
        DeskLanOps.Request, DeskLanOps.Stop,
    ];

    // What a viewer who may only watch still sends: acknowledgements, the wish for a fresh picture, its size and
    // quality, sound, the list of windows (ViewOnly.Allowed has it too) and the answer to a login question. No keys, no pointer, no clipboard, no controller.
    private static readonly HashSet<string> WhenWatching =
    [
        "screen.ack", "screen.key", "screen.config", "screen.audio", "screen.auth", "screen.windows", DeskLanOps.Request, DeskLanOps.Stop,
    ];

    public static bool Allowed(string op, bool watchOnly) => watchOnly ? WhenWatching.Contains(op) : FromViewer.Contains(op);

    // Step 14 B: whether a screen.usb.* event of a session may pass at all, either way (the rest of the events: always). Never for a viewer without an account, never when the
    // server's setting "USB-Weiterleitung" (DeskSettings.Usb) is off; "view" is Allowed's (the host's state events still reach a watching viewer).
    public static bool UsbAllowed(string op, bool anonymous, bool usbOn) => !DeskUsbOps.IsUsb(op) || (!anonymous && usbOn);

    // Step 15: whether a screen.lan.* event may pass at all, either way. Never for a viewer without an account.
    public static bool LanAllowed(string op, bool anonymous) => !DeskLanOps.IsLan(op) || !anonymous;

    // Step 15: a picture that belongs on the direct connection only (DeskApi.PicturePyrowave: hundreds of megabits a second) - a server drops it, whoever sent it.
    public static bool DirectOnly(AgentFrame frame) =>
        frame.Op == "screen.video" && frame.Data?["picture"] is System.Text.Json.Nodes.JsonValue value && value.TryGetValue<string>(out var picture) && picture == DeskApi.PicturePyrowave;

    // What a viewer may send in one frame, by op: the clipboard and the microphone carry a payload (the other side takes up to AgentWire.MaxMessageBytes); everything else is a few
    // numbers or a word and is dropped above this size - a viewer who may only watch, or one who has no business sending more, must not be able to hand the machine a big message.
    public const int SmallFrameBytes = 64 * 1024;

    private static readonly HashSet<string> WithPayload = ["screen.clip.set", "screen.clip.chunk", "screen.mic"];

    public static bool SizeAllowed(AgentFrame frame)
    {
        if (WithPayload.Contains(frame.Op))
        {
            return true;
        }

        // The header as it goes out (escaped): a text of "<" grows to six times its size.
        var header = frame.Data is null ? 0 : System.Text.Encoding.UTF8.GetByteCount(frame.Data.ToJsonString());

        // Step 14 B: a USB data frame carries up to DeskUsbLimits.MaxChunk of raw USB/IP bytes, its header is as small as any other.
        if (frame.Op == DeskUsbOps.Data)
        {
            return frame.Payload.Length <= DeskUsbLimits.MaxChunk && header <= SmallFrameBytes;
        }

        return frame.Payload.Length + header <= SmallFrameBytes;
    }
}
