namespace Mat.Remote.Contracts.Desk;

// GET /app/api/desk/info (anonymous): { "api": 1, "kind": "matgate", "name": "...", "version": "...", "quickDesk": true, "features": ["screen","clipboard","audio","files","h264","viewmode","pcid"] } ("unattended" too, where the server takes devices).
// "quickDesk" says whether a host may register without more than a name; "quickDeskMode" says how (DeskApi.QuickOn/QuickInvite/QuickOff).
public sealed record DeskInfo(
    int Api,
    string Kind,
    string Name,
    string Version,
    bool QuickDesk,
    IReadOnlyList<string> Features)
{
    public string QuickDeskMode { get; init; } = DeskApi.QuickOn;
}

// POST /api/desk/quick (anonymous, 10 a minute per address): a host asks for an id.
// PcKey (step 10, feature "pcid"): the key of this PC for this server (PcKey.Compute) - the server then gives the PC the same fixed id every time (kept 90 days without use,
// see DeskRegistry) instead of a random one that is gone with the connection. There is no way to ask for a particular id: whatever else a request carries is ignored.
// 400 {"error":"bad_pckey"} when PcKey is not a key; 409 {"error":"id_in_use"} when this PC's id is connected right now (another program of the same PC, the PC's installed agent, another user
// of the same PC, or a connection that the server has not yet noticed to be dead). DeskHost then asks again without the key and gets a random id for this start (DeskHost.FixedIdBusy).
// Link (step 16, the field "l" of the file name): the code of a permanent link (DeskQuickLink, DeskApi.QuickLinkLength characters) instead of an invitation - it counts like one ("invite": both,
// "off": neither). A link code in Invite counts the same (the server tells the two by their length). 403 {"error":"organisation_blocked"} when the server blocked the organisation behind it.
// Device (step 17): what the host is - DeskDevices.Phone or DeskDevices.Tablet; absent (or anything else) is a PC. Shown in the viewers' list (DeskSessionEntry.Device).
public sealed record QuickRequest(string? Name, string? Os, string? Version, string? Invite, string? PcKey = null, string? Link = null, string? Device = null);

// Step 17: the kinds of device a host can be (QuickRequest.Device, DeskSessionEntry.Device).
public static class DeskDevices
{
    public const string Pc = "pc";
    public const string Phone = "phone";
    public const string Tablet = "tablet";

    // Anything that is not a phone or a tablet is a PC (an older host says nothing).
    public static string Normalize(string? device) => device?.Trim().ToLowerInvariant() switch
    {
        Phone => Phone,
        Tablet => Tablet,
        _ => Pc,
    };
}

// The answer. The token is shown once; "expiresIfIdle" is how long (seconds) the id lives without a connection.
// PcId: the id is this PC's fixed one (the request carried a PcKey and the server keeps it); KeptDays: how many days without use it is kept (only with PcId).
public sealed record QuickResponse(string DeskId, string AttachToken, int ExpiresIfIdle)
{
    // Left out of the JSON when false: the answer for a host without a key is exactly what it always was.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool PcId { get; init; }

    public int? KeptDays { get; init; }
}

// The "error" of a refused POST /api/desk/quick besides quickdesk_off, invite_required, invite_unknown, too_many_requests, too_many_hosts and bad_request.
public static class QuickErrors
{
    public const string IdInUse = "id_in_use";
    public const string BadPcKey = "bad_pckey";

    // Step 16: the invitation or permanent link belongs to an organisation the server's administrator blocked (the download of such a code: 403 as well).
    public const string OrganisationBlocked = "organisation_blocked";
}

// What GET /app/api/desk/sessions lists: a host the user may see. Kind: "quick" or "device".
// ViewMode: the host can be asked for the mode "view" (watch only): a device always, a QuickDesk host when its program says so in its hello (an older one does not);
// the entry of an older server has none (false).
public sealed record DeskSessionEntry(string DeskId, string Name, string Os, string Kind, DateTimeOffset Since, string? Invite, bool Busy)
{
    // Left out of the JSON when false (an older server says nothing: the same).
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ViewMode { get; init; }

    // Somebody is connected to it right now and in which mode ("view" / "control"); null when nobody (Busy then is false).
    public string? ActiveMode { get; init; }

    // Step 16: who took it - the shown name of the person who is connected, or who has been asking for at most 30 seconds (DeskRegistry.TakenByAsking), so that two supporters
    // do not call the same customer; null when nobody. Busy stays as it was.
    public string? TakenBy { get; init; }

    // Step 16: the design the host came with (the one of its invitation or permanent link) and the permanent link's code; null for none.
    public string? DesignId { get; init; }

    public string? Link { get; init; }

    // Step 17: what the host is (DeskDevices.Phone / Tablet); left out for a PC, so the entry of a PC stays what it was.
    public string? Device { get; init; }

    // Step 17: the host can only be watched (its program says DeskApi.HostFeatureViewOnly - QuickDesk for iOS): a viewer offers neither "Steuern" nor "Steuerung anfragen".
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ViewOnly { get; init; }
}

// POST /app/api/desk/invites. DesignId (step 16, feature "brand"): the design QuickDesk shows for this invitation (null: the one the server picks for the person, if any);
// 400 {"error":"unknown_design"} when it is not one the person may use.
public sealed record InviteRequest(string? Note, string? DesignId = null);

// The answer: the code, until when it counts, and where the renamed host program comes from (GET /desk/quick/{code}/{os}, step 6).
public sealed record InviteResponse(string Code, string? Note, DateTimeOffset Expires, IReadOnlyDictionary<string, string> Downloads)
{
    // Step 16: the design of the invitation (null: none).
    public string? DesignId { get; init; }

    // Feature "invites": when it was made (GET InvitesPath gives it; null in the answer of an older server).
    public DateTimeOffset? Created { get; init; }
}

// POST /app/api/token (anonymous, the end of the app's sign-in in the browser): the app trades the one-time code it got at its own address for its token. The
// code verifier is the secret only the app knows (PKCE), the redirect address the one it gave when it asked. 400 {"error":"invalid_grant"} when the code is wrong,
// used, run out, or for another verifier or address.
public sealed record AppTokenRequest(string? Code, string? CodeVerifier, string? RedirectUri);

// The person an app signed in as.
public sealed record AppUserInfo(Guid Id, string UserName, string DisplayName);

// The answer: the device's token (shown once, "Authorization: Bearer ..." from then on), the id of the device and the person.
public sealed record AppTokenResponse(string Token, Guid DeviceId, AppUserInfo User);

// POST /app/api/desk/devices (Bearer mgd_..., a ThixDesk token): the app is about to install the agent on this computer as a service ("Unbeaufsichtigter Zugriff") and
// asks the server for the device. The server assigns it to the signed-in person - or to one of their groups (GroupId from GET /app/api/desk/groups: the group's
// members may then connect, the person who registered it keeps the right to take it away) - and gives it a fixed Desk-ID and the token the agent attaches with.
// ReplaceDeskId: the person's own device again (the app was reinstalled, the agent has to be set up anew): the token is changed, the id stays.
// InstallId: what tells this computer from another one of the same name (a hash of the system's machine id, up to 64 letters and digits; the server cleans it): GET /app/api/desk/devices
// gives it back, so that an app finds its own device again - and not that of another computer with the same name.
// 400 {"error":"bad_request"}, 403 {"error":"not_allowed"} (the person may not make a connection of this kind: one of their own, or one for a group), 404 {"error":"unknown_group"} / {"error":"unknown_device"},
// 409 {"error":"too_many_devices"}, 501 {"error":"not_supported"}.
// PcKey (step 10, feature "pcid"): the key of this PC for this server (PcKey.Compute): the device then gets this PC's fixed id (the same one QuickDesk and ThixDesk "Diesen PC freigeben" show)
// instead of a random one - for a new device, and also for ReplaceDeskId, when the PC's id is free; when another device already holds it, the device gets a random id as before.
public sealed record DeviceRequest(string? Name, string? Os, string? Version, Guid? GroupId, string? ReplaceDeskId, string? InstallId = null, string? PcKey = null);

// The answer. The agent's token is shown once (the server keeps it for the agent's attach, like a connection password). Assigned: "user", or "group" with GroupName.
public sealed record DeviceResponse(string DeskId, string AgentToken, string Name, string Assigned, string? GroupName);

// What GET /app/api/desk/devices lists: the devices this person registered (online or not). Assigned as in DeviceResponse.
// Step 11: Origin (DeviceOrigins - empty for a device made before), Supporter (the shown name of the account that set it up), Created, LastSeen (the last time its agent was
// connected; null when it never was or the host program does not know) and - only in the administrator's overview (GET ...?scope=all) - Owner (the user name of the account it belongs to).
// All of them are left out of the JSON when null.
public sealed record DeviceEntry(string DeskId, string Name, string Os, bool Online, string Assigned, string? GroupName, string? InstallId = null)
{
    public string? Origin { get; init; }

    public string? Supporter { get; init; }

    public string? Owner { get; init; }

    public DateTimeOffset? Created { get; init; }

    public DateTimeOffset? LastSeen { get; init; }
}

// Where an installed device came from: ThixDesk's "Unbeaufsichtigter Zugriff" (the person's own app) or QuickDesk's "Dauerhafter Zugriff" (a supporter offered it in a running session and
// the person at the PC agreed). The server sets it from how the device was made - the client does not say.
public static class DeviceOrigins
{
    public const string ThixDesk = "thixdesk";
    public const string QuickDesk = "quickdesk";

    public static string Normalize(string? origin) => origin is ThixDesk or QuickDesk ? origin : "";
}

// POST /api/desk/permit (anonymous - the permit is the key; ten a minute for an address like POST /api/desk/quick): the installer (matgate-agent setup --desk --permit-file) that QuickDesk
// started with the administrator's rights trades the one-time permit - which the server gave the host after the person at the PC said yes (desk.permit) - for the device. The server makes
// the device for the supporter's account (Origin "quickdesk") exactly as POST /app/api/desk/devices does for ThixDesk: fixed Desk-ID of this PC, token of the agent (shown once).
// PcKey must be the key of the PC that is in the session (PcKey.Compute for this server) - the permit is bound to it. InstallId as in DeviceRequest.
// Errors: 400 bad_request, 403 permit_invalid (unknown, used, run out, another PC's key - all the same), 410 session_ended (the session has ended: nothing is set up), 403 unattended_off (the
// administrator switched "Dauerhafter Zugriff aus QuickDesk" off meanwhile), 403 not_allowed (the supporter may not make devices), 409 too_many_devices, 429 too_many_requests, 501 not_supported.
public sealed record PermitRequest(string? Permit, string? Name, string? Os, string? Version, string? InstallId, string? PcKey);

// The answer: the device (DeskId, the token of the agent - shown once - and its name) and what the Programs list and the notice on the PC say: Supporter (shown name) and Server (the
// server's display name).
public sealed record PermitResponse(string DeskId, string AgentToken, string Name, string Supporter, string Server);

// POST /api/desk/permit/undo (anonymous - the permit and the agent's token together are the key): the installation failed after the permit was traded; the device is taken away again
// (204; 404 when there is nothing to undo - unknown, too late (15 minutes), or not this token).
public sealed record PermitUndoRequest(string? Permit, string? AgentToken);

public static class PermitErrors
{
    public const string Invalid = "permit_invalid";
    public const string SessionEnded = "session_ended";
    public const string Off = "unattended_off";
    public const string NotAllowed = "not_allowed";
    public const string TooManyDevices = "too_many_devices";
}

// What GET /app/api/desk/groups lists: the groups this person belongs to, for the choice at the registration.
public sealed record DeskGroupEntry(Guid Id, string Name);

public static class DeviceAssignment
{
    public const string User = "user";
    public const string Group = "group";
}

// The messages of the handshake between a viewer and a QuickDesk host; the server only passes them on (the host checks the
// password and asks the person at the machine). Every one is an event of the screen wire (the AgentWire frame's Data) and carries
// "session". The viewer starts, the host answers; the pictures (screen.*) begin after DeskAccepted.
public static class DeskOps
{
    // viewer -> host
    public const string Hello = "desk.hello";
    public const string Password = "desk.password";

    // The server tells the host that the viewer is gone (left before or after the answer): the question closes, the session ends.
    public const string Bye = "desk.bye";

    // viewer -> host (step 10): in the running session "view", the viewer asks for control (DeskControlRequest). The host asks the person at the machine (default: no)
    // and answers with desk.mode.
    public const string RequestControl = "desk.requestControl";

    // host -> viewer
    public const string Auth = "desk.auth";
    public const string Accepted = "desk.accepted";
    public const string Denied = "desk.denied";

    // host -> viewer (step 10): the mode of the running session changed, or a request for control was answered (DeskModeChanged). The server also sends one right after
    // desk.accepted (reason "start") with the mode the session starts in, so that a page that only sees the frames after the acceptance knows it.
    public const string Mode = "desk.mode";

    // server -> host (step 17 B, DeskHandover): an accepted session moved to this socket from the one it began on (DeskApi.HostFeatureHandover). Screen is what the viewer's
    // screen.open asked (the same object as the request's data) when the screen was open already: the host sends pictures for it as if it had answered that request, beginning
    // with screen.monitor and a key picture.
    public const string Handover = "desk.handover";

    // either way (step 17 C, DeskText): a text of the supporter for the person at the host, or of that person for the supporter - and the answer to it (DeskTextState). Only in an accepted
    // session with a host that says DeskApi.HostFeatureText and a viewer whose desk.hello says "text": true.
    public const string Text = "desk.text";
    public const string TextState = "desk.textState";

    // ---- step 11 B: "Dauerhaften Zugriff anbieten" (docs/thixdesk-plan.md) ----
    // viewer -> server (DeskOfferPermanent): in a running, accepted session with a QuickDesk host the supporter offers permanent access. The server checks everything it can know (setting, rights, limit,
    // the host's feature) and answers the viewer with desk.permanent; only then does it pass the offer on to the host:
    // server -> host (DeskPermanentOffer): the question for the person at the PC. Nothing happens without their yes.
    public const string OfferPermanent = "desk.offerPermanent";

    // host -> server (DeskPermanentReply): the person's answer.
    public const string PermanentReply = "desk.permanentReply";

    // server -> host (DeskPermit): after a yes, the one-time permit for the installer. server -> host (DeskPermanentCancel): the question is void (the supporter left, the time ran out).
    public const string Permit = "desk.permit";
    public const string PermanentCancel = "desk.permanentCancel";

    // host -> server (DeskPermitResult): how the installation ended on the PC (cancelled at the question for administrator rights, failed, done).
    public const string PermitResult = "desk.permitResult";

    // server -> viewer (DeskPermanentState): where the offer is.
    public const string Permanent = "desk.permanent";

    // server -> the agent of an installed device (event, no session): the device was taken away on the server - an agent that an app set up (DeskManaged) removes itself.
    public const string Uninstall = "desk.uninstall";

    // server -> host (step 13, DeskRelayOrder): open this session's screen leg at a relay node. Only to a host with DeskApi.HostFeatureRelay.
    public const string Relay = "desk.relay";

    // host -> server (step 13, DeskRelayFailed): the host could not reach the node (the server ends the session for the viewer).
    public const string RelayFailed = "desk.relayFailed";

    public const string Prefix = "desk.";
}

// desk.offerPermanent from the viewer: nothing but the session (the session is the one it is in).
public sealed record DeskOfferPermanent(string Session);

// desk.offerPermanent to the host: who offers (Supporter: the shown name of the account - the server says it, the viewer cannot claim it), which server (its display name), and Offer: the
// number the answer has to carry (one question at a time per host).
public sealed record DeskPermanentOffer(string Session, string Offer, string Supporter, string Server);

public sealed record DeskPermanentReply(string Session, string Offer, bool Allow);

public sealed record DeskPermanentCancel(string Session, string Offer);

// desk.permit to the host: the one-time permit (DeskApi.PermitPrefix + 43 characters; 10 minutes, once, for this session, this PC and this supporter), what the installer shows in the Programs list.
public sealed record DeskPermit(string Session, string Offer, string Permit, int ExpiresIn, string Supporter, string Server);

public sealed record DeskPermitResult(string Session, string Offer, bool Ok, string? Reason = null);

// desk.permanent to the viewer. State: "asked" (the question is on the PC's screen), "granted" (the person said yes; the installation starts), "registered" (the installer traded the permit: the
// device exists, DeskId says which), "done" (the host reports the agent installed), "declined" (the person said no), "timeout" (nobody answered), "failed" (Reason: "cancelled" - the question for
// administrator rights was declined -, "install_failed", "session_ended", "permit_invalid"), "refused" (nothing was asked; Reason: DeskPermanentRefusals).
public sealed record DeskPermanentState(string Session, string State, string? Reason = null, string? DeskId = null);

public static class DeskPermanentStates
{
    public const string Asked = "asked";
    public const string Granted = "granted";
    public const string Registered = "registered";
    public const string Done = "done";
    public const string Declined = "declined";
    public const string Timeout = "timeout";
    public const string Failed = "failed";
    public const string Refused = "refused";
}

// Why an offer was not even passed on: "off" (the administrator switched it off), "not_supported" (this server takes no devices), "not_a_quickdesk" (not a QuickDesk host: a device needs no
// offer), "host_unsupported" (an older program that cannot ask), "no_pckey" (no machine id: the permit could not be bound to the PC), "not_allowed" (the supporter's rights do not allow devices),
// "limit" (the account has as many devices as it may), "pending" (a question is open already), "pause" (the person said no a moment ago: try again later), "too_many" (three offers in this
// session), "not_accepted" (the session was not accepted yet).
public static class DeskPermanentRefusals
{
    public const string Off = "off";
    public const string NotSupported = "not_supported";
    public const string NotAQuickDesk = "not_a_quickdesk";
    public const string HostUnsupported = "host_unsupported";
    public const string NoPcKey = "no_pckey";
    public const string NotAllowed = "not_allowed";
    public const string Limit = "limit";
    public const string Pending = "pending";
    public const string Pause = "pause";
    public const string TooMany = "too_many";
    public const string NotAccepted = "not_accepted";
}

// desk.uninstall to an agent: the device was taken away (Reason "removed").
public sealed record DeskUninstall(string Reason);

// The viewer's first message. The server adds what the host may trust and the viewer cannot claim: the name of the supporter,
// the server's name, and whether the supporter made the invitation this host started with (then no password, the question stays).
// Mode (step 10): what the viewer wants - DeskModes.View (watch only) or DeskModes.Control; absent = control (an older viewer). The host names it when it asks the person at the machine.
// Anonymous/Limit (step 13): the viewer has no account (Viewer is then DeskApi.AnonymousViewer, InviteOwner always false - the password is always asked); the session may run Limit seconds
// from desk.accepted (DeskApi.AnonymousLimit). Only the server/node sets them, from what it checked itself - a host that knows them (HostFeatureAnonymous) names the connection
// "ANONYME VERBINDUNG" and ends it itself when the time is up.
public sealed record DeskHello(string Session, string? Viewer = null, string? Server = null, bool InviteOwner = false, string? Picture = null, string? Quality = null, string? Mode = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Anonymous { get; init; }

    public int? Limit { get; init; }

    // Step 17 C: the viewer takes texts (desk.text). The viewer says it; the server passes it on only to a host that knows texts (left out otherwise).
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Text { get; init; }
}

// The host's answer: does it want a password?
// "AttemptsLeft" is set when the host asks again after a wrong password (three tries, then DeskDenied "password" and a lock of 30 seconds).
public sealed record DeskAuth(string Session, bool PasswordRequired)
{
    public int? AttemptsLeft { get; init; }
}

public sealed record DeskPassword(string Session, string Password);

// After the person at the machine said yes. Mode (step 10): the mode the session runs in - the host sets it (a host that knows modes always does); the server tells the viewer
// the one that counts (control for a host that does not say, view when it forces watching: a device the person may only watch). A viewer goes by the one it gets from the server.
// Until (step 13): when a limited (anonymous) session ends - the host sets it, the server passes it on; null = no limit.
public sealed record DeskAccepted(string Session, string? Mode = null)
{
    public DateTimeOffset? Until { get; init; }
}

// Reasons: "password" (wrong, too often), "declined" (the person said no), "busy" (somebody else watches), "gone" (the host left),
// "timeout" (nobody answered), "view_unsupported" (step 10: the host cannot do the mode "view" - an older program; the server says it, the viewer may connect to control).
public sealed record DeskDenied(string Session, string Reason);

public static class DeskDeniedReasons
{
    public const string Password = "password";
    public const string Declined = "declined";
    public const string Busy = "busy";
    public const string Gone = "gone";
    public const string Timeout = "timeout";
    public const string ViewUnsupported = "view_unsupported";
}

// The two modes of a session (step 10). In "view" the viewer gets picture and sound, and nothing it sends reaches the machine - no mouse, no keys, no Ctrl+Alt+Del, no clipboard,
// no file, no change of the machine's resolution. The host enforces it (DeskHost), and so does the server (DeskRelay), whatever the viewer shows.
public static class DeskModes
{
    public const string View = "view";
    public const string Control = "control";

    // Anything that is not "view" is control (an older viewer sends nothing).
    public static string Normalize(string? mode) => string.Equals(mode, View, StringComparison.Ordinal) ? View : Control;
}

// desk.requestControl: the viewer of a session in "view" asks for control.
public sealed record DeskControlRequest(string Session);

// desk.mode: the session's mode is now Mode, and why. Reasons: "start" (the mode the session starts in), "granted" (the person at the host said yes to a request, or a device granted it
// itself: control), "revoked" (the person at the host took control back: view), "declined" (the person said no: still view), "timeout" (nobody answered the request in time: still
// view), "unsupported" (the host cannot ask: still view), "notallowed" (the viewer may only watch this device: still view).
public sealed record DeskModeChanged(string Session, string Mode, string Reason);

public static class DeskModeReasons
{
    public const string Start = "start";
    public const string Granted = "granted";
    public const string Revoked = "revoked";
    public const string Declined = "declined";
    public const string Timeout = "timeout";
    public const string Unsupported = "unsupported";
    public const string NotAllowed = "notallowed";
}

// What a host allows in a session besides the picture, told to the viewer when the screen opens and whenever the person at the machine switches
// one off or on (the event DeskSessionOps.Features, from the host through the server). A viewer that never gets it (an older host) shows none of
// the switches. "Clipboard": text and pictures both ways; "Files": the viewer may send files, which land in the host's Downloads folder (and nowhere
// else); "Audio": the host's sound. MaxFileBytes and MaxFiles are the host's limits for one transfer.
// Step 14: "Usb" = the viewer may offer USB devices (screen.usb.offer); "UsbReason" says why not (DeskUsbReasons: off, no_driver, platform, view_only, anonymous) or "installable" (yes,
// but the driver is installed first, after asking the person). An older host leaves both out: no USB.
// Step 15: "Lan" = the host knows the direct connection (DeskLanOps; it may still answer "unavailable"), "LanReason" why not (DeskLanReasons). An older host leaves both out:
// a viewer may still ask (screen.lan.request) and gives up when nothing answers.
public sealed record DeskSessionFeatures(string Session, bool Clipboard, bool Files, bool Audio, long MaxFileBytes, int MaxFiles, bool Usb = false, string? UsbReason = null, bool Lan = false, string? LanReason = null)
{
    // Step 17 C: the host takes texts (desk.text) and shows them to its person. Left out when not (every PC).
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Text { get; init; }
}

// The events of a session beyond the handshake. Like the pictures they are screen events (the AgentWire frame's Data, with "session"), so a
// server that passes the screen on passes these on as well. The viewer's side of a file transfer reuses the clipboard's upload events:
// screen.clip.begin { id, to: "downloads", files: [{ name, size }] }, screen.clip.chunk { id, index, offset } + bytes, screen.clip.end { id }.
public static class DeskSessionOps
{
    // host -> viewer: DeskSessionFeatures.
    public const string Features = "screen.desk.features";

    // host -> viewer: a transfer arrived { id, files: [{ name, size }] } (the names as saved: the host may have renamed them), or did not
    // { id, reason, message } (see DeskFileRefusals).
    public const string FileDone = "screen.file.done";
    public const string FileFailed = "screen.file.failed";

    // "to" of screen.clip.begin: the one place a viewer can put files.
    public const string ToDownloads = "downloads";
}

public static class DeskFileRefusals
{
    // The person at the machine switched files off.
    public const string Off = "off";
    public const string TooLarge = "toolarge";
    public const string TooMany = "toomany";
    public const string Invalid = "invalid";
    public const string Failed = "failed";
}

// Step 17 B: desk.handover - see DeskOps.Handover (null Screen is left out: DeskApi.Json).
public sealed record DeskHandover(string Session, string Viewer, string Mode)
{
    public System.Text.Json.Nodes.JsonObject? Screen { get; init; }

    // Step 17 C: as in DeskHello - the viewer of this session takes texts.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Text { get; init; }
}
