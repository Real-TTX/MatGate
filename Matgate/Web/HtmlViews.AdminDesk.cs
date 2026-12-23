using Mat.Remote.Contracts.Desk;
using Matgate.Models;

namespace Matgate.Web;

// Administration -> Remote maintenance (the Desk-API, docs/thixdesk-plan.md): how this server treats QuickDesk, what an app calls it, and the
// journal of desk sessions (who looked at which machine, when, and what the person at the machine said).
public sealed partial class HtmlViews
{
    private static string DeskAdminPanel(HttpContext context, DeskAdminData desk, bool de)
    {
        string When(DateTimeOffset at) => at.ToLocalTime().ToString(de ? "dd.MM.yyyy HH:mm" : "yyyy-MM-dd HH:mm");

        string Outcome(string outcome) => outcome switch
        {
            "accepted" => de ? "Zugelassen" : "Allowed",
            "declined" => de ? "Abgelehnt" : "Declined",
            "password" => de ? "Kennwort falsch" : "Wrong password",
            "busy" => de ? "Besetzt" : "Busy",
            "timeout" => de ? "Keine Antwort" : "No answer",
            "gone" => de ? "Rechner weg" : "Machine gone",
            "view_unsupported" => de ? "Nur ansehen nicht möglich (alter Rechner)" : "View only not possible (older program)",
            _ => de ? "Ohne Antwort beendet" : "Ended without an answer",
        };

        // Step 13: why the server ended a session (only the ones it ended itself are worth a word).
        string? EndReason(string? reason) => reason switch
        {
            "time_limit" => de ? "Zeitlimit" : "time limit",
            "admin" => de ? "vom Administrator beendet" : "ended by the administrator",
            _ => null,
        };

        // Step 14 B: why a USB device ended (DeskUsbReasons; said once, in the line of the device - the column's own reason is for sessions only).
        string? UsbReason(string? reason) => reason switch
        {
            null or "" => null,
            "viewer" => de ? "vom Supporter" : "by the supporter",
            "customer" => de ? "am Rechner" : "at the machine",
            "unplugged" => de ? "abgezogen" : "unplugged",
            "ended" => de ? "Sitzungsende" : "session ended",
            "error" => de ? "Fehler" : "error",
            "timeout" => de ? "keine Antwort" : "no answer",
            "view_only" => de ? "Nur ansehen" : "view only",
            "off" => de ? "ausgeschaltet" : "switched off",
            "class" => de ? "Eingabegerät/Hub gesperrt" : "input device/hub blocked",
            "iso" => de ? "isochron gesperrt" : "isochronous, blocked",
            "bad_offer" => de ? "Deskriptor ungültig" : "bad descriptor",
            _ => reason,
        };

        string ModeName(string mode) => mode switch
        {
            DeskModes.View => de ? "Nur ansehen" : "View only",
            DeskModes.Control => de ? "Steuern" : "Control",
            _ => "",
        };

        string ModeOf(Mat.Desk.Server.DeskLogEntry entry) => ModeName(entry.Mode ?? "") is { Length: > 0 } name
            ? name + (entry.ControlGranted ? (de ? " → Steuern erlaubt" : " → control granted") : "")
            : "";

        // The journal also holds what happened to a person's installed devices; those lines are no sessions and say what they are instead of an answer that never came.
        string? DeviceEvent(Mat.Desk.Server.DeskLogEntry entry) => entry.Kind switch
        {
            "Desk device registered" => de ? "Gerät eingerichtet" : "Device set up",
            "Desk device renewed" => de ? "Gerät erneuert" : "Device renewed",
            "Desk device removed" => de ? "Gerät entfernt" : "Device removed",
            "Desk permanent access offered" => de ? "Dauerhaften Zugriff angeboten" : "Permanent access offered",
            "Desk permanent access granted" => de ? "Dauerhafter Zugriff erlaubt (am Rechner)" : "Permanent access allowed (at the machine)",
            "Desk permanent access declined" => de ? "Dauerhafter Zugriff abgelehnt (am Rechner)" : "Permanent access declined (at the machine)",
            "Desk permanent access timeout" => de ? "Dauerhafter Zugriff: keine Antwort" : "Permanent access: no answer",
            "Desk permanent access cancelled" => de ? "Dauerhafter Zugriff: Angebot zurückgezogen" : "Permanent access: offer withdrawn",
            "Desk permanent access installed" => de ? "Dauerhafter Zugriff eingerichtet" : "Permanent access set up",
            "Desk permanent access failed" => de ? "Dauerhafter Zugriff fehlgeschlagen (" + entry.Outcome + ")" : "Permanent access failed (" + entry.Outcome + ")",
            "Desk permanent access refused" => de ? "Dauerhaftes Angebot nicht weitergegeben (" + entry.Outcome + ")" : "Permanent offer not passed on (" + entry.Outcome + ")",
            // Step 14 B: a USB device of the supporter (Origin: name, VID:PID, id and - when detached - the bytes; EndReason: why it was detached).
            "Desk USB attached" => (de ? "USB angeschlossen: " : "USB attached: ") + entry.Origin,
            "Desk USB detached" => (de ? "USB getrennt: " : "USB detached: ") + entry.Origin + (UsbReason(entry.EndReason) is { } why ? " (" + why + ")" : ""),
            _ => null,
        };

        string Mode(string value, string label, string hint) =>
            $$"""<label class="mat-check"><input type="radio" name="quickDesk" value="{{A(value)}}"{{Checked(desk.Settings.QuickDesk == value)}}><span>{{E(label)}} <span class="muted">– {{E(hint)}}</span></span></label>""";

        var settings = $$"""
            <form method="post" action="/admin/desk/settings" class="mat-card bf-card is-on" data-desk-settings>
                {{Csrf(context)}}
                <div class="mat-card__head"><h3 class="mat-card__title">{{(de ? "Einstellungen" : "Settings")}}</h3></div>
                <div class="mat-card__body">
                    <fieldset class="settings-group">
                        <legend>{{(de ? "QuickDesk ohne Installation" : "QuickDesk without installation")}}</legend>
                        {{Mode(DeskApi.QuickOn, de ? "An" : "On", de ? "mit oder ohne Einladung" : "with or without an invitation")}}
                        {{Mode(DeskApi.QuickInvite, de ? "Nur mit Einladung" : "Only with an invitation", de ? "nur Programme, die ein Benutzer erstellt hat" : "only programs a user made")}}
                        {{Mode(DeskApi.QuickOff, de ? "Aus" : "Off", de ? "kein Rechner bekommt eine ID" : "no machine gets an ID")}}
                    </fieldset>
                    <fieldset class="settings-group">
                        <legend>{{(de ? "Erlaubt" : "Allowed")}}</legend>
                        <label class="mat-check"><input type="checkbox" name="quickDeskUnattended" value="on"{{Checked(desk.Settings.QuickDeskUnattended)}}><span>{{(de ? "Dauerhafter Zugriff aus QuickDesk" : "Permanent access from QuickDesk")}} <span class="muted">– {{(de ? "der Kunde stimmt am Rechner zu" : "the customer agrees at the machine")}}</span></span></label>
                        <label class="mat-check"><input type="checkbox" name="anonymousConnections" value="on"{{Checked(desk.Settings.AnonymousConnections)}} data-desk-anonymous><span>{{(de ? "Verbinden ohne Konto" : "Connecting without an account")}} <span class="muted">– {{(de ? "mit Nachfrage am Rechner, höchstens 15 Minuten" : "with the question at the machine, 15 minutes at most")}}</span></span></label>
                        <label class="mat-check"><input type="checkbox" name="usb" value="on"{{Checked(desk.Settings.Usb)}} data-desk-usb><span>{{(de ? "USB-Geräte weiterleiten" : "Redirecting USB devices")}} <span class="muted">– {{(de ? "mit Zustimmung am Rechner" : "with consent at the machine")}}</span></span></label>
                    </fieldset>
                    <div class="mat-form__grid adm-fields">
                        <label class="mat-field"><span class="mat-label">{{(de ? "Anzeigename" : "Display name")}}</span><input class="mat-input" type="text" name="displayName" value="{{A(desk.Settings.DisplayName)}}" maxlength="60" placeholder="MatGate" autocomplete="off"><small class="muted">{{(de ? "So heißt dieser Server in den Apps und in der Rückfrage." : "This server's name in the apps and in the question.")}}</small></label>
                        <label class="mat-field"><span class="mat-label">{{(de ? "Geräte je Konto (höchstens)" : "Devices per account (at most)")}}</span><input class="mat-input" type="number" name="maxDevices" min="1" max="{{DeskApi.MaxDevicesPerAccountLimit}}" value="{{desk.Settings.MaxDevicesPerAccount}}" data-desk-max-devices></label>
                    </div>
                </div>
                <div class="bf-card-foot"><button type="submit" class="mat-btn mat-btn--primary">{{Icon("save")}}{{T(context, "Save")}}</button></div>
            </form>
            """;

        var rows = string.Join("", desk.Recent.Select(entry => $$"""
            <tr>
                <td data-sort-value="{{entry.Started.UtcDateTime:O}}">{{E(When(entry.Started))}}{{(entry.Ended is { } ended ? " – " + E(ended.ToLocalTime().ToString("HH:mm")) : "")}}</td>
                <td>{{E(entry.UserName)}}{{(entry.Anonymous ? " <span class=\"mat-pill mat-pill--plain\" data-desk-log-anonymous>" + (de ? "anonym" : "anonymous") + "</span> <span class=\"muted\">" + E(entry.Address ?? "") + "</span>" : "")}}{{(entry.Node is { } node ? " <span class=\"mat-pill mat-pill--plain\">" + E((de ? "über " : "via ") + node) + "</span>" : "")}}</td>
                <td>{{E(entry.HostName)}} <span class="muted">{{E(DeskApi.FormatId(entry.DeskId))}}</span></td>
                <td><span class="mat-pill mat-pill--plain">{{E(entry.HostKind == "device" ? (de ? "Gerät" : "Device") : "QuickDesk")}}</span></td>
                <td>{{E(ModeOf(entry))}}</td>
                <td>{{E(DeviceEvent(entry) ?? Outcome(entry.Outcome))}}{{(!entry.Kind.StartsWith("Desk USB", StringComparison.Ordinal) && EndReason(entry.EndReason) is { } why ? " <span class=\"muted\">(" + E(why) + ")</span>" : "")}}</td>
            </tr>
            """));
        var headers = $$"""<th data-sortable>{{(de ? "Zeit" : "Time")}}</th><th data-sortable>{{(de ? "Wer" : "Who")}}</th><th data-sortable>{{(de ? "Rechner" : "Machine")}}</th><th data-sortable>{{(de ? "Art" : "Kind")}}</th><th data-sortable>{{(de ? "Modus" : "Mode")}}</th><th data-sortable>{{(de ? "Ergebnis" : "Result")}}</th>""";
        var log = DataTable(de ? "Sitzungen suchen..." : "Search sessions...", headers, rows, de ? "Noch keine Desk-Sitzung." : "No desk session yet.", 6, 15, "", "");

        string Origin(string origin) => origin switch
        {
            DeviceOrigins.ThixDesk => "MatDesk",
            DeviceOrigins.QuickDesk => "QuickDesk",
            _ => de ? "von Hand" : "by hand",
        };

        var deviceRows = string.Join("", desk.Devices.Select(device => $$"""
            <tr data-desk-device>
                <td>{{E(device.Name)}} <span class="muted">{{E(device.Os)}}</span></td>
                <td>{{E(DeskApi.FormatId(device.DeskId))}}</td>
                <td><span class="mat-pill mat-pill--plain" data-desk-origin="{{A(device.Origin ?? "")}}">{{E(Origin(device.Origin ?? ""))}}</span></td>
                <td>{{E(string.IsNullOrEmpty(device.Supporter) ? device.Owner ?? "" : device.Supporter)}} <span class="muted">{{E(device.Owner ?? "")}}</span></td>
                <td><span class="mat-pill mat-pill--plain">{{E(device.Online ? (de ? "online" : "online") : (de ? "offline" : "offline"))}}</span></td>
                <td data-sort-value="{{(device.LastSeen is { } seen ? seen.UtcDateTime.ToString("O") : "")}}">{{E(device.LastSeen is { } at ? When(at) : "–")}}</td>
            </tr>
            """));
        var deviceHeaders = $$"""<th data-sortable>{{(de ? "Gerät" : "Device")}}</th><th data-sortable>ID</th><th data-sortable>{{(de ? "Herkunft" : "Origin")}}</th><th data-sortable>{{(de ? "Supporter" : "Supporter")}}</th><th data-sortable>{{(de ? "Zustand" : "State")}}</th><th data-sortable>{{(de ? "Zuletzt gesehen" : "Last seen")}}</th>""";
        var devices = $$"""
            <section class="mat-card bf-section" data-desk-devices>
                <h3>{{(de ? "Geräte (dauerhafter Zugriff)" : "Devices (permanent access)")}}</h3>
                <p class="muted">{{(de ? "Ohne Nachfrage erreichbar. Entfernen unter Verbindungen." : "Reachable without asking. Remove them under Connections.")}}</p>
                {{DataTable(de ? "Geräte suchen..." : "Search devices...", deviceHeaders, deviceRows, de ? "Noch kein Gerät eingerichtet." : "No device set up yet.", 6, 15, "", "")}}
            </section>
            """;

        // Step 13: an anonymous session says so (and until when it may run), one on a relay node names the node.
        string LiveExtras(Mat.Desk.Server.DeskActiveSession session) =>
            (session.Anonymous ? $" <span class=\"mat-pill mat-pill--plain\" data-desk-live-anonymous>{(de ? "anonym" : "anonymous")}</span>" : "")
            + (session.Until is { } until ? $" <span class=\"muted\">{E((de ? "bis " : "until ") + until.ToLocalTime().ToString("HH:mm"))}</span>" : "")
            + (session.Node is { } node ? $" <span class=\"mat-pill mat-pill--plain\" data-desk-live-node=\"{A(node)}\">{E((de ? "über " : "via ") + node)}</span>" : "")
            + (session.Anonymous && session.Session is { } id
                ? $" <form method=\"post\" action=\"/admin/desk/close\" style=\"display:inline\" data-desk-live-close>{Csrf(context)}<input type=\"hidden\" name=\"session\" value=\"{A(id)}\"><button type=\"submit\" class=\"mat-btn mat-btn--danger\">{(de ? "Beenden" : "End")}</button></form>"
                : "");

        var live = desk.Active.Count == 0
            ? ""
            : $$"""
                <section class="mat-card bf-section" data-desk-live>
                    <h3>{{(de ? "Laufende Sitzungen" : "Running sessions")}}</h3>
                    <ul class="muted">
                        {{string.Join("", desk.Active.Select(session => $"<li data-desk-live-row data-mode=\"{A(session.Mode ?? "waiting")}\">{E(session.Viewer)} → {E(session.HostName)} <span class=\"muted\">{E(DeskApi.FormatId(session.DeskId))}</span> <span class=\"mat-pill mat-pill--plain\">{E(session.Mode is null ? (de ? "wartet auf Zustimmung" : "waiting for permission") : session.Mode == DeskModes.View ? (de ? "sieht" : "watching") : (de ? "steuert" : "controlling"))}</span>{LiveExtras(session)}</li>"))}}
                    </ul>
                </section>
                """;

        return $$"""
            {{settings}}
            {{live}}
            {{devices}}
            {{(desk.Branding is { } branding ? DeskBrandingPanel(context, branding, de) : "")}}
            <section class="mat-card bf-section">
                <h3>{{(de ? "QuickDesk erstellen" : "Create QuickDesk")}}</h3>
                <p class="muted">{{(de ? "Ein Programm ohne Installation für den, dem du helfen willst." : "A program without installation for the person you want to help.")}}</p>
                <p><a class="mat-btn mat-btn--primary" href="/desk/quick" data-desk-quick-link-admin>{{Icon("plus")}}<span>{{(de ? "QuickDesk erstellen" : "Create QuickDesk")}}</span></a></p>
            </section>
            <section class="mat-card bf-section">
                <h3>{{(de ? "Protokoll der Desk-Sitzungen" : "Desk sessions")}}</h3>
                {{log}}
            </section>
            """;
    }
}
