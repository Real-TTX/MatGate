using System.Text.Json.Serialization;

namespace Mat.Remote.Contracts.Desk;

// Step 14 B (docs/thixdesk-plan.md): a USB device at the VIEWER's PC appears at the HOST's PC for the length of a session. The bytes are USB/IP (the viewer's
// usbipd listens on 127.0.0.1, the host's virtual host controller attaches to a loopback port of the host program) and travel unread as screen events of the
// session, so a server that carries the screen carries them (DeskApi.FeatureUsb says the server passes them on). Windows <-> Windows first.
//
// Rules the HOST keeps (not the viewer, not the server):
//  - only in a session that was accepted, only in "control", never for an anonymous viewer;
//  - the person at the PC says yes to each device (DeskUsbRequest), default "no";
//  - the descriptor the host reads from the USB/IP import (not what the viewer claims in the offer) decides what is blocked (DeskUsbClasses.Blocked);
//  - every device is detached when the session ends, control is taken back, the person switches USB off, or the viewer detaches it.
public static class DeskUsbOps
{
    // viewer -> host: DeskUsbOffer. The viewer wants to attach one of its devices.
    public const string Offer = "screen.usb.offer";

    // host -> viewer: DeskUsbState (asked, installing, attached, denied, blocked, detached).
    public const string State = "screen.usb.state";

    // both ways: { session, id, seq } + payload = raw USB/IP bytes (at most DeskUsbLimits.MaxChunk).
    public const string Data = "screen.usb.data";

    // both ways: { session, id, bytes } = this many bytes of the other side's data were taken off the wire (flow control, DeskUsbLimits.Window).
    public const string Ack = "screen.usb.ack";

    // both ways: { session, id, reason } - the device is gone (DeskUsbReasons).
    public const string Detach = "screen.usb.detach";

    public static bool IsUsb(string op) => op is Offer or State or Data or Ack or Detach;

    // What a viewer sends (the server passes these on, never in "view", never for an anonymous viewer).
    public static bool FromViewer(string op) => op is Offer or Data or Ack or Detach;
}

public static class DeskUsbLimits
{
    // Devices attached in one session at once.
    public const int MaxDevices = 4;

    // One data frame.
    public const int MaxChunk = 256 * 1024;

    // Bytes in flight per device and direction before the sender waits for an ack.
    public const int Window = 1024 * 1024;

    // How long the person at the PC has to answer.
    public static readonly TimeSpan AnswerTime = TimeSpan.FromMinutes(2);
}

public static class DeskUsbStates
{
    public const string Asked = "asked";
    public const string Installing = "installing";
    public const string Attached = "attached";
    public const string Denied = "denied";
    public const string Blocked = "blocked";
    public const string Detached = "detached";
}

public static class DeskUsbReasons
{
    // blocked
    public const string Class = "class";          // keyboard/mouse (HID boot), hub
    public const string Isochronous = "iso";      // webcam, microphone, USB audio: not usable over the internet
    public const string Off = "off";              // the person or the server switched USB off
    public const string Limit = "limit";          // DeskUsbLimits.MaxDevices, or the person said no (or nothing) twice in this session
    public const string Busy = "busy";            // the id is in use / a question is open (one at a time)
    public const string NoDriver = "no_driver";   // the virtual host controller is not installed and cannot be
    public const string ViewOnly = "view_only";
    public const string Anonymous = "anonymous";
    public const string Platform = "platform";    // the host's system cannot attach (macOS, Linux for now)
    public const string BadOffer = "bad_offer";   // malformed offer / descriptor

    // detached
    public const string Viewer = "viewer";
    public const string Customer = "customer";
    public const string Unplugged = "unplugged";
    public const string Ended = "ended";
    public const string Error = "error";
    public const string Timeout = "timeout";

    // DeskSessionFeatures.UsbReason besides Off/NoDriver/Platform/ViewOnly/Anonymous: the driver is missing but the host can install it (it asks the person first).
    public const string Installable = "installable";
}

// viewer -> host. Id: 8-32 characters [A-Za-z0-9-], chosen by the viewer per attach. Vid/Pid/Class/Name are what the viewer SAYS - the host shows them in its
// question but decides by the descriptor of the import - except Class 3 (HID): a device with any HID interface must be offered with Class 3 (the question then says it may act as an
// input device), the host blocks HID it sees in a device offered otherwise. BusId is the USB/IP bus id of the device at the viewer's usbipd (the host asks it in OP_REQ_IMPORT).
public sealed record DeskUsbOffer(
    string Session,
    string Id,
    string BusId,
    int Vid,
    int Pid,
    int Class,
    string Name,
    string? Maker = null,
    string? Serial = null);

// host -> viewer.
public sealed record DeskUsbState(string Session, string Id, string State, string? Reason = null, string? Name = null);

// What the host asks its person (DeskHostOptions.ConfirmUsb). Viewer = the name the server put in the hello (anonymous never gets here). MaybeInput: the device has a
// HID interface that is not a boot keyboard/mouse (a security key, a dongle) - the dialog says "Dieses Gerät kann sich als Eingabegerät melden".
// InstallsDriver: the driver is not there yet; the dialog says it will be installed (administrator rights).
public sealed record DeskUsbRequest(string Session, string Id, string Viewer, string Name, int Vid, int Pid, string Kind, bool MaybeInput, bool InstallsDriver);

// The device classes (bInterfaceClass / bDeviceClass) the host blocks or names. Only the descriptor the host read counts.
public static class DeskUsbClasses
{
    public const int Audio = 0x01;
    public const int Hid = 0x03;
    public const int Hub = 0x09;
    public const int Video = 0x0E;
    public const int AudioVideo = 0x10;

    // HID boot interface: subclass 1, protocol 1 = keyboard, 2 = mouse.
    public static bool IsBootKeyboardOrMouse(int cls, int subClass, int protocol) => cls == Hid && subClass == 1 && protocol is 1 or 2;

    // A word for the kind of device, for the question at the PC (German/English by the caller).
    public static string Kind(int cls) => cls switch
    {
        0x02 or 0x0A => "serial",
        Hid => "hid",
        0x06 => "camera",
        0x07 => "printer",
        0x08 => "storage",
        0x0B => "smartcard",
        0xE0 => "wireless",
        0xFF => "vendor",
        Audio or Video or AudioVideo => "media",
        _ => "other",
    };
}

// A device the viewer remembers for a computer (DeskConnectionSettings.Usb): matched by Vid/Pid and, when given, the serial number. Auto: offered when the session
// starts without a click (the person at the PC is still asked).
public sealed record DeskUsbRule(int Vid, int Pid, string? Serial = null, string? Name = null, bool Auto = false)
{
    [JsonIgnore]
    public string Key => $"{Vid:x4}:{Pid:x4}" + (string.IsNullOrEmpty(Serial) ? "" : ":" + Serial);
}
