using Matgate.Models;
using Matgate.Services;

namespace Matgate.Web;

// The pages around HandoffService: the card in Administration -> Sign-in, the key once after it was made, and what the supporter sees while QuickDesk starts at the other computer.
public sealed partial class HtmlViews
{
    private static string HandoffPanel(HttpContext context)
    {
        if (context.RequestServices.GetService<HandoffService>() is not { } handoff)
        {
            return "";
        }

        var de = Language(context) == "de";
        var since = handoff.Since;
        return $$"""
            <section class="mat-card sso-card{{(since is null ? "" : " is-on")}}" data-handoff>
                <header class="sso-card-head"><div><h3>MatHub</h3><p class="muted">{{E(de
                    ? "„Remotedesktop“ und „Mithelfen“ in MatHub öffnen sich hier. Trage den Schlüssel dort unter System ein."
                    : "\"Remote desktop\" and \"Help\" in MatHub open here. Enter the key there under System.")}}</p></div>
                    <span class="sso-state">{{E(since is null ? (de ? "Aus" : "Off") : (de ? "An" : "On"))}}</span></header>
                <div class="mat-btn-row mat-btn-row--plain">
                    <form method="post" action="/admin/handoff">{{Csrf(context)}}<button type="submit" class="mat-btn mat-btn--secondary" data-handoff-new>{{Icon("key")}}<span>{{E(since is null ? (de ? "Schlüssel anlegen" : "Make a key") : (de ? "Neuer Schlüssel" : "New key"))}}</span></button></form>
                    {{(since is null ? "" : $"""<form method="post" action="/admin/handoff/remove">{Csrf(context)}<button type="submit" class="mat-btn mat-btn--danger" data-handoff-remove>{Icon("trash")}<span>{E(de ? "Trennen" : "Disconnect")}</span></button></form>""")}}
                </div>
            </section>
            """;
    }

    public string HandoffKey(HttpContext context, MatgateUser user, string key)
    {
        var de = Language(context) == "de";
        var title = de ? "Schlüssel für MatHub" : "Key for MatHub";
        return Layout(context, user, title, $$"""
            <div class="mat-page mat-page--narrow">
                <header class="mat-page__head"><div class="mat-page__title"><h1>{{E(title)}}</h1></div></header>
                <section class="mat-card"><div class="mat-card__body">
                    <p>{{E(de ? "Kopiere ihn jetzt: Er wird nur dieses eine Mal gezeigt." : "Copy it now: it is shown this once only.")}}</p>
                    <p><code data-handoff-key style="overflow-wrap:anywhere">{{E(key)}}</code></p>
                </div></section>
                <div class="mat-btn-row mat-btn-row--plain"><a class="mat-btn mat-btn--primary" href="/admin?tab=sso">{{Icon("check")}}<span>{{E(de ? "Fertig" : "Done")}}</span></a></div>
            </div>
            """);
    }

    public string HandoffHelp(HttpContext context, MatgateUser user, string name)
    {
        var de = Language(context) == "de";
        var title = de ? $"QuickDesk startet: {name}" : $"QuickDesk starts: {name}";
        return Layout(context, user, title, $$"""
            <div class="mat-page mat-page--narrow">
                <header class="mat-page__head"><div class="mat-page__title"><h1>{{E(title)}}</h1></div></header>
                <section class="mat-card" data-handoff-help><div class="mat-card__body">
                    <p>{{E(de ? "Öffne MatDesk: Der Rechner steht dort unter den wartenden Sitzungen. Du siehst ihn, sobald die Person zustimmt." : "Open MatDesk: the computer is there among the waiting sessions. You see it as soon as the person agrees.")}}</p>
                </div></section>
            </div>
            """);
    }
}
