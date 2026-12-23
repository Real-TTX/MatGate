using Mat.Desk.Server;
using Mat.Remote.Contracts.Desk;
using Matgate.Models;
using Matgate.Services;

namespace Matgate.Web;

// Step 16 E (docs/thixdesk-plan.md): QuickDesk in an own design and permanent links - the section of Administration -> Remote maintenance, the page of a design, the page of a link
// and the public page of a link (/q/<code>). What they show comes from DeskBrandingService; nothing here reads or writes a file.
public sealed partial class HtmlViews
{
    private const string DeskBrandStyles = """
        <style>
            .desk-brand-logo { border: 1px solid var(--line); border-radius: 12px; height: 64px; object-fit: contain; width: 64px; }
            .desk-brand-swatch { border: 1px solid var(--line); border-radius: 6px; display: inline-block; height: 16px; vertical-align: middle; width: 16px; }
            .desk-brand-code { font-family: ui-monospace, Consolas, monospace; letter-spacing: .12em; }
            .desk-brand-grid { display: grid; gap: 12px; grid-template-columns: repeat(auto-fill, minmax(280px, 1fr)); }
            .desk-brand-grid textarea { min-height: 84px; }
            .desk-brand-previews { display: grid; gap: 12px; grid-template-columns: repeat(auto-fill, minmax(260px, 1fr)); margin-top: 8px; }
            .desk-brand-preview { border: 1px solid var(--line); border-radius: 14px; display: grid; gap: 8px; padding: 14px; }
            .desk-brand-preview.is-light { background: #FFFFFF; color: #1A1B20; }
            .desk-brand-preview.is-dark { background: #1A1B20; color: #F2F2F5; }
            .desk-brand-preview-head { align-items: center; display: flex; gap: 10px; }
            .desk-brand-preview-head img { height: 40px; object-fit: contain; width: 40px; }
            .desk-brand-preview-button { border-radius: 8px; font-weight: 600; padding: 6px 10px; text-align: center; }
            .desk-brand-preview small { opacity: .7; }
            .desk-brand-actions { display: flex; flex-wrap: wrap; gap: 6px; }
            .desk-brand-actions form { display: inline; }
        </style>
        """;

    // The section of Administration -> Remote maintenance: the designs and the permanent links of the server.
    private static string DeskBrandingPanel(HttpContext context, DeskBrandingAdminData branding, bool de)
    {
        string When(DateTimeOffset at) => at.ToLocalTime().ToString(de ? "dd.MM.yyyy HH:mm" : "yyyy-MM-dd HH:mm");
        var designNames = branding.Designs.ToDictionary(design => design.Id, design => design.InternalName);

        var designRows = string.Join("", branding.Designs.Select(design => $$"""
            <tr data-desk-design="{{A(design.Id)}}">
                <td><span class="server-name-cell">{{(design.HasLogo ? $"""<img class="desk-brand-logo" style="height:28px;width:28px" src="{A(DeskApi.BrandLogoPath(design.Id, design.Version))}" alt=""> """ : "")}}<a href="/admin/desk/designs/{{A(design.Id)}}">{{E(design.InternalName)}}</a>{{(design.IsDefault ? $""" <span class="mat-pill mat-pill--plain" data-desk-design-default>{(de ? "Standard" : "Default")}</span>""" : "")}}</span></td>
                <td>{{E(design.DisplayName)}}</td>
                <td>{{(design.Accent is { } accent ? $"""<span class="desk-brand-swatch" style="background:{A(accent)}"></span> {E(accent)}""" : "–")}}</td>
                <td>{{branding.Links.Count(link => link.DesignId == design.Id)}}</td>
                <td data-sort-value="{{design.UpdatedAt.UtcDateTime:O}}">{{E(When(design.UpdatedAt))}}</td>
            </tr>
            """));
        var designHeaders = $"""<th data-sortable>{E(de ? "Name" : "Name")}</th><th data-sortable>{E(de ? "Anzeigename" : "Display name")}</th><th>{E(de ? "Akzent" : "Accent")}</th><th data-sortable>{E(de ? "Links" : "Links")}</th><th data-sortable>{E(de ? "Geändert" : "Changed")}</th>""";
        var newDesign = $$"""<a class="mat-btn mat-btn--primary" href="/admin/desk/designs/new" data-desk-design-new>{{Icon("plus")}}<span>{{E(de ? "Neues Design" : "New design")}}</span></a>""";

        string QueueName(string queue) => queue == DeskQueues.Server
            ? (de ? "Server (alle mit „Server-Warteschlange bedienen“)" : "Server (everybody who serves the server's waiting queue)")
            : DeskQueues.GroupOf(queue) is { } group && branding.Groups.FirstOrDefault(candidate => candidate.Id == group) is { } found
                ? (de ? "Gruppe " : "Group ") + found.Name
                : (de ? "Gruppe gelöscht" : "Group deleted");

        var linkRows = string.Join("", branding.Links.Select(link => $$"""
            <tr data-desk-link="{{A(link.Code)}}">
                <td><a class="desk-brand-code" href="/admin/desk/links/{{link.Id}}">{{E(link.Code)}}</a>{{(link.Enabled ? "" : $""" <span class="mat-pill mat-pill--plain" data-desk-link-off>{(de ? "aus" : "off")}</span>""")}}<br><small class="muted">{{E(link.Note ?? "")}}</small></td>
                <td>{{E(designNames.GetValueOrDefault(link.DesignId, "?"))}}</td>
                <td>{{E(QueueName(link.Queue))}}</td>
                <td data-sort-value="{{link.Downloads}}">{{link.Downloads}}</td>
                <td data-sort-value="{{link.Connections}}">{{link.Connections}}</td>
                <td data-sort-value="{{(link.LastUsed is { } used ? used.UtcDateTime.ToString("O") : "")}}">{{E(link.LastUsed is { } at ? When(at) : "–")}}</td>
                <td><button type="button" class="mat-btn mat-btn--secondary" data-desk-quick-copy="{{A(branding.PublicBase + "/q/" + link.Code)}}">{{Icon("copy")}}<span>{{E(de ? "Link kopieren" : "Copy link")}}</span></button></td>
            </tr>
            """));
        var linkHeaders = $"""<th data-sortable>{E(de ? "Code" : "Code")}</th><th data-sortable>{E("Design")}</th><th data-sortable>{E(de ? "Warteschlange" : "Waiting queue")}</th><th data-sortable>{E(de ? "Downloads" : "Downloads")}</th><th data-sortable>{E(de ? "Verbindungen" : "Connections")}</th><th data-sortable>{E(de ? "Zuletzt benutzt" : "Last used")}</th><th></th>""";
        var newLink = branding.Designs.Count == 0
            ? ""
            : $$"""<a class="mat-btn mat-btn--primary" href="/admin/desk/links/new" data-desk-link-new>{{Icon("plus")}}<span>{{E(de ? "Neuer Dauer-Link" : "New permanent link")}}</span></a>""";

        return $$"""
            {{DeskBrandStyles}}
            <section class="mat-card bf-section" data-desk-designs>
                <h3>{{E(de ? "QuickDesk im eigenen Design" : "QuickDesk in your own design")}}</h3>
                <p class="muted">{{E(de
                    ? "Name, Logo, Farbe und Texte, die QuickDesk zeigt."
                    : "Name, logo, colour and texts QuickDesk shows.")}}</p>
                {{DataTable(de ? "Designs suchen..." : "Search designs...", designHeaders, designRows, de ? "Noch kein Design – QuickDesk sieht aus wie immer." : "No design yet - QuickDesk looks as always.", 5, 10, "", newDesign)}}
            </section>
            <section class="mat-card bf-section" data-desk-links>
                <h3>{{E(de ? "Dauer-Links" : "Permanent links")}}</h3>
                <p class="muted">{{E(de
                    ? "Download-Link ohne Ablauf, für die Website oder die E-Mail-Signatur."
                    : "A download link without an end, for the website or the e-mail signature.")}}</p>
                {{(branding.Designs.Count == 0 ? $"""<p class="muted" data-desk-links-need-design>{E(de ? "Für einen Dauer-Link braucht es zuerst ein Design." : "A permanent link needs a design first.")}</p>""" : "")}}
                {{DataTable(de ? "Links suchen..." : "Search links...", linkHeaders, linkRows, de ? "Noch kein Dauer-Link." : "No permanent link yet.", 7, 10, "", newLink)}}
            </section>
            <script>
                (() => {
                    for (const button of document.querySelectorAll('[data-desk-links] [data-desk-quick-copy]')) {
                        button.addEventListener('click', async () => {
                            try { await navigator.clipboard.writeText(button.dataset.deskQuickCopy); button.classList.add('copied'); } catch { }
                        });
                    }
                })();
            </script>
            """;
    }

    // The page of a design (new: design null). values: what the form sent when it came back with errors.
    public string DeskDesignPage(HttpContext context, MatgateUser user, DeskDesign? design, DeskDesignInput? values, IReadOnlyList<DeskFieldError> errors, int links)
    {
        var de = Language(context) == "de";
        var isNew = design is null;
        var v = values ?? (design is null
            ? new DeskDesignInput(null, null, null, null, null, null, null, null, null, false)
            : new DeskDesignInput(design.InternalName, design.DisplayName, design.Accent, design.Welcome, design.Note, design.Phone, design.Email, design.Web, design.QuestionNote, design.IsDefault));
        string ErrorOf(string field) => errors.FirstOrDefault(error => error.Field == field) is { } error
            ? $"""<small class="error-text" data-desk-design-error="{A(field)}">{E(error.Text(de))}</small>"""
            : "";
        string Text(string name, string label, string? value, int max, string hint = "", string type = "text") =>
            $$"""<label class="mat-field"><span class="mat-label">{{E(label)}}</span><input class="mat-input" type="{{type}}" name="{{name}}" maxlength="{{max}}" value="{{A(value)}}" autocomplete="off">{{(hint.Length == 0 ? "" : $"""<small class="muted">{E(hint)}</small>""")}}{{ErrorOf(name)}}</label>""";
        string Area(string name, string label, string? value, int max, string hint) =>
            $$"""<label class="mat-field"><span class="mat-label">{{E(label)}}</span><textarea class="mat-textarea" name="{{name}}" maxlength="{{max}}">{{E(value)}}</textarea><small class="muted">{{E(hint)}}</small>{{ErrorOf(name)}}</label>""";

        var accent = DeskBrandColours.Of(v.Accent);
        var accentNote = accent is { Adjusted: true }
            ? $"""<small class="muted" data-desk-design-adjusted>{E(de ? $"Angepasst für Lesbarkeit: hell {accent.Light}, dunkel {accent.Dark}." : $"Adjusted for legibility: light {accent.Light}, dark {accent.Dark}.")}</small>"""
            : "";
        var logo = design is { HasLogo: true }
            ? $$"""<div><img class="desk-brand-logo" src="{{A(DeskApi.BrandLogoPath(design.Id, design.Version))}}" alt="" data-desk-design-logo><label class="mat-check"><input type="checkbox" name="removeLogo" value="on"><span>{{E(de ? "Logo entfernen" : "Remove logo")}}</span></label></div>"""
            : "";

        string Preview(string mode, string colour) => $$"""
            <div class="desk-brand-preview is-{{mode}}" data-desk-design-preview="{{mode}}">
                <div class="desk-brand-preview-head">{{(design is { HasLogo: true } ? $"""<img src="{A(DeskApi.BrandLogoPath(design.Id, design.Version))}" alt="">""" : "")}}<strong>{{E(DeskBrandText.Clean(v.DisplayName, DeskBrandLimits.NameLength) ?? "QuickDesk")}}</strong></div>
                <span>{{E(DeskBrandText.Clean(v.Welcome, DeskBrandLimits.WelcomeLength) ?? (de ? "Ihr Support kann gleich auf diesen PC zugreifen …" : "Your support can access this PC in a moment …"))}}</span>
                <span class="desk-brand-preview-button" style="background:{{A(colour)}};color:{{A(Matgate.Services.DeskBrandColours.OnAccent(colour))}}">{{E(de ? "ID und Kennwort" : "ID and password")}}</span>
                <small>{{E(de ? "Verbunden über diesen Server · Bereitgestellt mit MatGate" : "Connected via this server · Provided with MatGate")}}</small>
            </div>
            """;

        var delete = isNew
            ? ""
            : $$"""
                <form method="post" action="/admin/desk/designs/{{A(design!.Id)}}/delete" data-confirm="{{A(de ? $"Design „{design.InternalName}“ löschen?" : $"Delete the design \"{design.InternalName}\"?")}}">
                    {{Csrf(context)}}
                    <button type="submit" class="mat-btn mat-btn--danger"{{(links > 0 ? " disabled title=\"" + A(de ? "Ein Dauer-Link nutzt dieses Design." : "A permanent link uses this design.") + "\"" : "")}}>{{Icon("trash")}}{{E(de ? "Löschen" : "Delete")}}</button>
                </form>
                """;
        var general = errors.Where(error => error.Field is "id").Select(error => SetNotice("error", E(error.Text(de)), attributes: "data-desk-design-failed"));
        var title = isNew ? (de ? "Neues Design" : "New design") : design!.InternalName;
        var body = $$"""
            {{DeskBrandStyles}}
            <div class="mat-page mat-page--narrow">
                {{PageHead(de, [new("Administration", "/admin"), new(de ? "Fernwartung" : "Remote maintenance", "/admin?tab=desk")], title)}}
                {{string.Join("", general)}}
                <form id="desk-design-form" method="post" enctype="multipart/form-data" action="{{(isNew ? "/admin/desk/designs" : $"/admin/desk/designs/{A(design!.Id)}")}}" class="mat-form" data-desk-design-form>
                    {{Csrf(context)}}
                    <section class="mat-card">
                        <div class="mat-card__head"><h2 class="mat-card__title">{{E(de ? "Name und Logo" : "Name and logo")}}</h2></div>
                        <div class="mat-card__body">
                        <div class="mat-form__grid desk-brand-grid">
                            {{Text("internalName", de ? "Interner Name (nur für Sie)" : "Internal name (only for you)", v.InternalName, DeskBrandLimits.InternalNameLength)}}
                            {{Text("displayName", de ? "Anzeigename (groß im Kopf von QuickDesk)" : "Display name (large in QuickDesk's head)", v.DisplayName, DeskBrandLimits.NameLength)}}
                            <label class="mat-field"><span class="mat-label">{{E(de ? "Logo (PNG oder JPEG)" : "Logo (PNG or JPEG)")}}</span><input class="mat-input" type="file" name="logo" accept="image/png,image/jpeg"><small class="muted">{{E(de ? $"Wird neu gezeichnet: quadratisch {DeskBrandLimits.LogoSize}×{DeskBrandLimits.LogoSize}, höchstens 200 KB. SVG geht nicht. Das Programmsymbol bleibt das von QuickDesk." : $"Drawn anew: square {DeskBrandLimits.LogoSize}×{DeskBrandLimits.LogoSize}, 200 KB at most. SVG is not possible. The program icon stays QuickDesk's.")}}</small>{{ErrorOf("logo")}}</label>
                            {{logo}}
                            <label class="mat-field"><span class="mat-label">{{E(de ? "Akzentfarbe" : "Accent colour")}}</span><input class="mat-input" type="text" name="accent" maxlength="7" pattern="#[0-9A-Fa-f]{6}" placeholder="#9333EA" value="{{A(v.Accent)}}" autocomplete="off"><small class="muted">{{E(de ? "#RRGGBB – geprüft gegen Hell und Dunkel (Kontrast mindestens 3:1)." : "#RRGGBB - checked against light and dark (contrast at least 3:1).")}}</small>{{accentNote}}{{ErrorOf("accent")}}</label>
                            <label class="mat-check"><input type="checkbox" name="isDefault" value="on"{{Checked(v.IsDefault)}}><span>{{E(de ? "Standard-Design (für Einladungen ohne Wahl)" : "Default design (for invitations without a choice)")}}</span></label>
                        </div>
                    </div></section>
                    <section class="mat-card">
                        <div class="mat-card__head"><h2 class="mat-card__title">{{E(de ? "Texte" : "Texts")}}</h2></div>
                        <div class="mat-card__body">
                        <div class="mat-form__grid desk-brand-grid">
                            {{Area("welcome", de ? "Begrüßung" : "Welcome", v.Welcome, DeskBrandLimits.WelcomeLength, de ? $"Bis {DeskBrandLimits.WelcomeLength} Zeichen, statt „Ihr Support kann gleich auf diesen PC zugreifen …“." : $"Up to {DeskBrandLimits.WelcomeLength} characters, instead of \"Your support can access this PC in a moment …\".")}}
                            {{Area("note", de ? "Hinweis für Kunden" : "Note for customers", v.Note, DeskBrandLimits.NoteLength, de ? $"Bis {DeskBrandLimits.NoteLength} Zeichen, Absätze, kein HTML." : $"Up to {DeskBrandLimits.NoteLength} characters, paragraphs, no HTML.")}}
                            {{Area("questionNote", de ? "Zusatz zur Rückfrage" : "Addition to the question", v.QuestionNote, DeskBrandLimits.QuestionNoteLength, de ? "Steht unter dem festen Satz der Rückfrage." : "Stands below the fixed sentence of the question.")}}
                        </div>
                    </div></section>
                    <section class="mat-card">
                        <div class="mat-card__head"><h2 class="mat-card__title">{{E(de ? "Kontakt" : "Contact")}}</h2></div>
                        <div class="mat-card__body">
                        <div class="mat-form__grid desk-brand-grid">
                            {{Text("phone", de ? "Telefon" : "Phone", v.Phone, DeskBrandLimits.PhoneLength, type: "tel")}}
                            {{Text("email", de ? "E-Mail" : "E-mail", v.Email, DeskBrandLimits.EmailLength, type: "email")}}
                            {{Text("web", de ? "Website (https)" : "Website (https)", v.Web, DeskBrandLimits.WebLength, type: "url")}}
                        </div>
                    </div></section>
                    <section class="mat-card">
                        <div class="mat-card__head"><h2 class="mat-card__title">{{E(de ? "Vorschau" : "Preview")}}</h2></div>
                        <div class="mat-card__body">
                        <div class="desk-brand-previews">{{Preview("light", accent?.Light ?? "#9333EA")}}{{Preview("dark", accent?.Dark ?? "#9333EA")}}</div>
                    </div></section>
                </form>
                {{FormActions(
                        $"""<button type="submit" form="desk-design-form" class="mat-btn mat-btn--primary">{Icon("save")}{T(context, "Save")}</button>""",
                        $"""<a class="mat-btn mat-btn--secondary" href="/admin?tab=desk">{Icon("arrow-left")}{T(context, "Back")}</a>""",
                        delete, sticky: true)}}
            </div>
            """;
        return Layout(context, user, title, body);
    }

    // The page of a permanent link (new: link null).
    public string DeskLinkPage(HttpContext context, MatgateUser user, DeskLinkRecord? link, IReadOnlyList<DeskDesign> designs, IReadOnlyList<UserGroup> groups, string publicBase, IReadOnlyList<DeskFieldError> errors)
    {
        var de = Language(context) == "de";
        var isNew = link is null;
        string When(DateTimeOffset at) => at.ToLocalTime().ToString(de ? "dd.MM.yyyy HH:mm" : "yyyy-MM-dd HH:mm");
        var designOptions = string.Join("", designs.Select(design =>
            $"""<option value="{A(design.Id)}"{Selected(link is null ? design.IsDefault : link.DesignId == design.Id)}>{E(design.InternalName)}</option>"""));
        var queue = link?.Queue ?? DeskQueues.Server;
        var queueOptions = $"""<option value="{A(DeskQueues.Server)}"{Selected(queue == DeskQueues.Server)}>{E(de ? "Server (alle mit „Server-Warteschlange bedienen“)" : "Server (everybody who serves the server's waiting queue)")}</option>"""
            + string.Join("", groups.OrderBy(group => group.Name, StringComparer.CurrentCultureIgnoreCase).Select(group =>
                $"""<option value="{A(DeskQueues.Group(group.Id))}"{Selected(queue == DeskQueues.Group(group.Id))}>{E((de ? "Gruppe " : "Group ") + group.Name)}</option>"""));
        var notices = string.Join("", errors.Select(error => SetNotice("error", E(error.Text(de)), attributes: "data-desk-link-failed")));
        var address = link is null ? "" : publicBase + "/q/" + link.Code;
        var info = link is null
            ? ""
            : $$"""
                <section class="mat-card" data-desk-link-info><div class="mat-card__body">
                    <p class="eyebrow">{{E(de ? "Adresse" : "Address")}}</p>
                    <h2 class="desk-brand-code" data-desk-link-code>{{E(link.Code)}}</h2>
                    <p><a href="/q/{{A(link.Code)}}" target="_blank" rel="noopener">{{E(address)}}</a> <button type="button" class="mat-btn mat-btn--secondary" data-desk-quick-copy="{{A(address)}}">{{Icon("copy")}}<span>{{E(de ? "Link kopieren" : "Copy link")}}</span></button></p>
                    <p class="muted">{{E(de
                        ? $"Downloads: {link.Downloads} · Verbindungen: {link.Connections} · zuletzt benutzt: {(link.LastUsed is { } used ? When(used) : "nie")}"
                        : $"Downloads: {link.Downloads} · Connections: {link.Connections} · last used: {(link.LastUsed is { } usedAt ? When(usedAt) : "never")}")}}</p>
                    <div class="desk-brand-actions">
                        <form method="post" action="/admin/desk/links/{{link.Id}}/regenerate" data-confirm="{{A(de ? "Neuen Code erzeugen? Der alte Link und schon geladene QuickDesk-Programme damit gelten sofort nicht mehr." : "Make a new code? The old link and QuickDesk programs already loaded with it stop working at once.")}}">{{Csrf(context)}}<button type="submit" class="mat-btn mat-btn--secondary" data-desk-link-regenerate>{{Icon("refresh")}}<span>{{E(de ? "Neu erzeugen" : "Regenerate")}}</span></button></form>
                        <form method="post" action="/admin/desk/links/{{link.Id}}/enable">{{Csrf(context)}}<input type="hidden" name="enabled" value="{{(link.Enabled ? "off" : "on")}}"><button type="submit" class="mat-btn mat-btn--secondary" data-desk-link-toggle>{{E(link.Enabled ? (de ? "Ausschalten" : "Switch off") : (de ? "Einschalten" : "Switch on"))}}</button></form>
                    </div>
                </div></section>
                """;
        var delete = isNew
            ? ""
            : $$"""<form method="post" action="/admin/desk/links/{{link!.Id}}/delete" data-confirm="{{A(de ? "Dauer-Link löschen? Er gilt sofort nicht mehr." : "Delete the permanent link? It stops working at once.")}}">{{Csrf(context)}}<button type="submit" class="mat-btn mat-btn--danger">{{Icon("trash")}}{{E(de ? "Löschen" : "Delete")}}</button></form>""";
        var title = isNew ? (de ? "Neuer Dauer-Link" : "New permanent link") : link!.Code;
        var body = $$"""
            {{DeskBrandStyles}}
            <div class="mat-page mat-page--narrow">
                {{PageHead(de, [new("Administration", "/admin"), new(de ? "Fernwartung" : "Remote maintenance", "/admin?tab=desk")], title)}}
                {{notices}}
                {{info}}
                <form id="desk-link-form" method="post" action="{{(isNew ? "/admin/desk/links" : $"/admin/desk/links/{link!.Id}")}}" class="mat-form" data-desk-link-form>
                    {{Csrf(context)}}
                    <section class="mat-card"><div class="mat-card__body">
                        <div class="mat-form__grid desk-brand-grid">
                            <label class="mat-field"><span class="mat-label">{{E("Design")}}</span><select class="mat-select" name="designId" required>{{designOptions}}</select></label>
                            <label class="mat-field"><span class="mat-label">{{E(de ? "Warteschlange" : "Waiting queue")}}</span><select class="mat-select" name="queue">{{queueOptions}}</select><small class="muted">{{E(de ? "Wer die wartenden Rechner sieht und sich ohne Kennwort verbindet." : "Who sees the waiting machines and connects without a password.")}}</small></label>
                            <label class="mat-field"><span class="mat-label">{{E(de ? "Notiz (intern)" : "Note (internal)")}}</span><input class="mat-input" name="note" maxlength="{{DeskBrandingService.LinkNoteLength}}" value="{{A(link?.Note)}}" placeholder="{{A(de ? "Website" : "Website")}}" autocomplete="off"></label>
                            <label class="mat-field"><span class="mat-label">{{E(de ? "Rechner gleichzeitig (höchstens)" : "Machines at once (at most)")}}</span><input class="mat-input" type="number" name="maxHosts" min="1" max="{{DeskBrandingService.MaxHostsLimit}}" value="{{link?.MaxHosts ?? DeskApi.QuickLinkMaxHosts}}"></label>
                            {{(isNew ? "" : $"""<label class="mat-check"><input type="checkbox" name="enabled" value="on"{Checked(link!.Enabled)}><span>{E(de ? "Eingeschaltet" : "Switched on")}</span></label>""")}}
                        </div>
                    </div></section>
                </form>
                {{FormActions(
                        $"""<button type="submit" form="desk-link-form" class="mat-btn mat-btn--primary">{Icon("save")}{T(context, "Save")}</button>""",
                        $"""<a class="mat-btn mat-btn--secondary" href="/admin?tab=desk">{Icon("arrow-left")}{T(context, "Back")}</a>""",
                        delete, sticky: true)}}
            </div>
            <script>
                (() => {
                    for (const button of document.querySelectorAll('[data-desk-quick-copy]')) {
                        button.addEventListener('click', async () => {
                            try { await navigator.clipboard.writeText(button.dataset.deskQuickCopy); button.classList.add('copied'); } catch { }
                        });
                    }
                })();
            </script>
            """;
        return Layout(context, user, title, body);
    }

    // /q/<code>: the public page of a permanent link - QuickDesk in the design, for Windows and Mac. link null: no such link (404). The server's address and "Bereitgestellt mit MatGate"
    // stay, whatever the design says (against a "false support").
    public string DeskLinkPublicPage(HttpContext context, DeskPublicLink? link, string server, Uri? publicAddress = null)
    {
        var de = Language(context) == "de";
        var light = link?.Accent?.Light ?? "#9333EA";
        var dark = link?.Accent?.Dark ?? "#9333EA";
        string Paragraphs(string? text) => text is null ? "" : string.Join("", text.Split("\n\n").Select(paragraph => $"""<p class="desk-q-note">{E(paragraph).Replace("\n", "<br>")}</p>"""));
        string Contact(DeskPublicLink found)
        {
            var parts = new List<string>();
            if (found.Phone is { } phone)
            {
                parts.Add($"""<a class="mat-btn mat-btn--secondary" href="tel:{A(phone.Replace(" ", ""))}">{E(de ? "Anrufen" : "Call")}</a>""");
            }

            if (found.Email is { } email)
            {
                parts.Add($"""<a class="mat-btn mat-btn--secondary" href="mailto:{A(email)}">{E(de ? "E-Mail" : "E-mail")}</a>""");
            }

            if (found.Web is { } web)
            {
                parts.Add($"""<a class="mat-btn mat-btn--secondary" href="{A(web)}" rel="noopener nofollow" target="_blank">{E(de ? "Website" : "Website")}</a>""");
            }

            return parts.Count == 0 ? "" : $"""<div class="desk-q-contact" data-desk-q-contact>{string.Join("", parts)}</div>""";
        }

        var content = link is null
            ? $$"""
                <h1 data-desk-q-gone>{{E(de ? "Dieser Link gilt nicht (mehr)" : "This link is not valid (any more)")}}</h1>
                <p class="muted">{{E(de ? "Fragen Sie Ihren Support nach einem neuen Link." : "Ask your support for a new link.")}}</p>
                """
            : $$"""
                <div class="desk-q-head">
                    {{(link.Logo is { } logo ? $"""<img class="desk-q-logo" src="{A(logo)}" alt="{A(link.DisplayName)}" width="72" height="72">""" : "")}}
                    <div>
                        <h1 class="desk-q-name" data-desk-q-name>{{E(link.DisplayName)}}</h1>
                        {{(link.DisplayName == link.Organisation ? "" : $"""<p class="muted">{E(link.Organisation)}</p>""")}}
                    </div>
                </div>
                <p class="desk-q-welcome">{{E(link.Welcome ?? (de ? "Laden Sie QuickDesk herunter und starten Sie es – Ihr Support kann dann auf diesen PC zugreifen, nachdem Sie zugestimmt haben." : "Download QuickDesk and start it - your support can then access this PC once you have agreed."))}}</p>
                {{Paragraphs(link.Note)}}
                <div class="desk-q-downloads" data-desk-q-downloads>
                    {{string.Join("", QuickDeskFiles.Systems.Select(system => $"""<a class="button{(system == QuickDeskFiles.Windows ? " primary" : "")}" href="/desk/quick/{A(link.Code)}/{A(system)}" download data-system="{A(system)}">{Icon("download")}<span>{E((de ? "QuickDesk herunterladen – " : "Download QuickDesk - ") + QuickSystemLabel(system, de))}</span></a>"""))}}
                </div>
                <p class="muted">{{E(de ? "Keine Installation nötig. Das Programm zeigt eine ID und ein Kennwort, fragt vor jedem Zugriff und endet mit dem Schließen." : "No installation needed. The program shows an ID and a password, asks before every access and ends when it is closed.")}}</p>
                {{(publicAddress is null ? "" : $"""<p class="desk-q-phone" data-desk-q-phone><a class="mat-btn mat-btn--secondary" href="{A(QuickDeskFiles.AppLink(publicAddress, link.Code, link: true))}">{Icon("arrow-right")}<span>{E(de ? "Auf dem iPhone oder iPad: in der App QuickDesk öffnen" : "On an iPhone or iPad: open in the app QuickDesk")}</span></a></p>""")}}
                <p class="muted">{{E(de ? "Auf dem Handy kann Ihr Support Ihren Bildschirm nur ansehen, nicht bedienen." : "On a phone your support can only view your screen, not operate it.")}}</p>
                {{Contact(link)}}
                """;
        var body = $$"""
            <style>
                .desk-q { --accent: {{light}}; --on-accent: {{Matgate.Services.DeskBrandColours.OnAccent(light)}}; margin: 40px auto; max-width: 560px; }
                @media (prefers-color-scheme: dark) { .desk-q { --accent: {{dark}}; --on-accent: {{Matgate.Services.DeskBrandColours.OnAccent(dark)}}; } }
                .desk-q .button.primary { background: var(--accent); border-color: var(--accent); color: var(--on-accent); }
                .desk-q-head { align-items: center; display: flex; gap: 16px; }
                .desk-q-logo { height: 72px; object-fit: contain; width: 72px; }
                .desk-q-name { margin: 0; }
                .desk-q-downloads { display: grid; gap: 8px; margin: 18px 0; }
                .desk-q-contact { display: flex; flex-wrap: wrap; gap: 8px; }
                .desk-q-server { font-size: 13px; margin-top: 22px; }
            </style>
            <section class="mat-card desk-q" data-desk-q><div class="mat-card__body">
                {{content}}
                <p class="muted desk-q-server" data-desk-q-server>{{E(de ? $"Verbunden über {server}" : $"Connected via {server}")}} · {{E(de ? "Bereitgestellt mit MatGate" : "Provided with MatGate")}}</p>
            </div></section>
            """;
        return Layout(context, null, link?.DisplayName ?? "QuickDesk", body, "login-main");
    }
}
