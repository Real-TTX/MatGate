using Matgate.Services;

namespace Matgate.Web;

// Signing in, its second step and the first administrator account: MatUi's centred card (mat-auth), the only pages without the
// menu. They are in MatUi's normal density - compact is for the pages behind them. The class login-submit is what the tests press.
public sealed partial class HtmlViews
{
    public string Login(HttpContext context, string? error = null)
    {
        var returnUrl = context.Request.Query["returnUrl"].ToString();
        var returnUrlField = string.IsNullOrWhiteSpace(returnUrl)
            ? ""
            : $"""<input type="hidden" name="returnUrl" value="{A(returnUrl)}">""";
        var de = Language(context) == "de";
        var query = context.Request.Query;
        var sso = context.RequestServices.GetService<SsoSettings>();
        error ??= query["sso"].ToString() switch
        {
            "failed" => de ? "Die Anmeldung über den Dienst hat nicht geklappt. Versuch es noch einmal." : "Signing in through the service did not work. Please try again.",
            "disabled" => de ? "Dieses Konto ist in MatGate gesperrt." : "This account is disabled in Matgate.",
            "unreachable" => de ? "Der Anmeldedienst ist gerade nicht erreichbar. Melde dich mit dem Passwort von MatGate an oder versuch es später." : "The sign-in service cannot be reached right now. Sign in with MatGate's password or try again later.",
            _ => null,
        };
        var notices = SignInError(error);
        var linking = query["link"] == "1";
        if (linking)
        {
            notices += $"""<div class="mat-alert mat-alert--info" role="status" data-sso-link-notice>{Icon("info")}<div class="mat-alert__body">{E(de
                ? "Für diese Adresse gibt es in MatGate schon ein Konto. Melde dich einmal mit dessen Passwort an - danach geht es auch über den Dienst."
                : "There already is a MatGate account for this address. Sign in with its password once - from then on the service works as well.")}</div></div>""";
        }

        var ssoButtons = sso is null || sso.Providers.Count == 0 || linking
            ? ""
            : $$"""
                <div class="mat-stack mat-stack--sm" data-login-sso>
                    {{string.Join("", sso.Providers.Select(provider => $$"""<a class="mat-btn mat-btn--secondary mat-btn--block login-sso-button" href="/login/sso/{{provider.Key}}{{(string.IsNullOrWhiteSpace(returnUrl) ? "" : "?returnUrl=" + Uri.EscapeDataString(returnUrl))}}" data-sso="{{provider.Key}}">{{Icon(provider.Key == SsoProvider.Entra ? "grid" : "shield")}}<span>{{E(de ? $"Mit {provider.Label} anmelden" : $"Sign in with {provider.Label}")}}</span></a>"""))}}
                </div>
                """;
        // Only the services, when so configured - the form stays reachable with ?local=1 (and for linking).
        var showForm = sso is null || !sso.SsoOnly || linking || query["local"] == "1";
        var divider = ssoButtons.Length > 0 && showForm ? $"""<div class="mat-divider mat-divider--text"><span>{E(de ? "oder" : "or")}</span></div>""" : "";

        // The password first, the services below it: that is the order every Mat app has. Where only the services may be used
        // the form stays in the page, hidden (scripts and password managers find it), and they stand alone.
        return SignInPage(context, "Login", T(context, "Sign in"), de ? "Willkommen zurück bei MatGate." : "Welcome back to MatGate.", $$"""
            {{notices}}
            <form method="post" action="/login" class="mat-form login-form"{{(showForm ? "" : " hidden")}}>
                {{returnUrlField}}
                {{SignInField("login-user", "username", T(context, "Username or email"), "text", "autocomplete=\"username\" autocapitalize=\"none\" spellcheck=\"false\" required autofocus")}}
                {{SignInField("login-password", "password", T(context, "Password"), "password", "autocomplete=\"current-password\" required")}}
                <button type="submit" class="mat-btn mat-btn--primary mat-btn--block login-submit">{{Icon("login")}}<span>{{T(context, "Sign in")}}</span></button>
            </form>
            {{divider}}
            {{ssoButtons}}
            """);
    }

    // The second step of signing in. Nobody is signed in here yet - what brings the browser here
    // is a short-lived, signed ticket in a cookie of its own, not half a session. That is also why
    // no name is shown: whoever does not have the password should not learn from this page whether
    // an account exists.
    public string TotpChallenge(HttpContext context, string? error = null)
    {
        var de = Language(context) == "de";
        return SignInPage(context, "Login", de ? "Zweiter Schritt" : "Second step", de
            ? "Der sechsstellige Code aus deiner Authenticator-App. Ein Wiederherstellungs-Code geht auch."
            : "The six-digit code from your authenticator app. A recovery code works too.", $$"""
            {{SignInError(error)}}
            <form method="post" action="/login/totp" class="mat-form login-form">
                {{SignInField("login-code", "code", "Code", "text", "inputmode=\"numeric\" autocomplete=\"one-time-code\" autocapitalize=\"none\" spellcheck=\"false\" required autofocus")}}
                <button type="submit" class="mat-btn mat-btn--primary mat-btn--block login-submit">{{Icon("login")}}<span>{{T(context, "Sign in")}}</span></button>
                <a class="mat-btn mat-btn--ghost mat-btn--block" href="/login">{{Icon("arrow-left")}}<span>{{(de ? "Noch einmal von vorn" : "Start over")}}</span></a>
            </form>
            """);
    }

    // First-run setup wizard: shown only while no user exists (see /setup endpoints); creates the
    // administrator account with username + email + password.
    public string Setup(HttpContext context, string? error = null, string? userName = null, string? email = null)
    {
        return SignInPage(context, T(context, "Initial setup"), T(context, "Initial setup"),
            T(context, "Welcome to MatGate! Create the administrator account to get started."), $$"""
            {{SignInError(error)}}
            <form method="post" action="/setup" class="mat-form login-form">
                {{SignInField("setup-user", "username", T(context, "Username"), "text", $"autocomplete=\"username\" autocapitalize=\"none\" spellcheck=\"false\" required autofocus minlength=\"3\" maxlength=\"64\" value=\"{A(userName ?? "")}\"")}}
                {{SignInField("setup-email", "email", T(context, "Email"), "email", $"autocomplete=\"email\" required maxlength=\"200\" value=\"{A(email ?? "")}\"")}}
                {{SignInField("setup-password", "password", T(context, "Password"), "password", "autocomplete=\"new-password\" minlength=\"10\" required")}}
                {{SignInField("setup-password-2", "passwordConfirm", T(context, "Confirm password"), "password", "autocomplete=\"new-password\" minlength=\"10\" required")}}
                <button type="submit" class="mat-btn mat-btn--primary mat-btn--block login-submit">{{Icon("check")}}<span>{{T(context, "Create admin account")}}</span></button>
            </form>
            """);
    }

    private static string SignInPage(HttpContext context, string title, string heading, string line, string content) => Layout(context, null, title, $$"""
        <div class="mat-auth mg-auth">
            <section class="mat-auth__card">
                <div class="mat-auth__brand">
                    <img class="mg-logo mg-logo--lg" src="{{BrandMarkUri}}" alt="">
                    <h1>{{E(heading)}}</h1>
                    <p class="mat-muted">{{E(line)}}</p>
                </div>
                {{content}}
            </section>
        </div>
        """, "login-main");

    /// <summary>A page for a person where the answer would be a bare status: an unknown address, a share that is gone, too many tries.</summary>
    public static string StatusPage(HttpContext context, int status, bool share)
    {
        var de = Language(context) == "de";
        var (heading, line, href, label) = status switch
        {
            StatusCodes.Status429TooManyRequests => (
                de ? "Zu viele Versuche" : "Too many tries",
                de ? "Bitte warte fünf Minuten und versuche es noch einmal." : "Please wait five minutes and try again.",
                "/login", de ? "Zur Anmeldung" : "To the sign-in"),
            _ when share => (
                de ? "Freigabe nicht gefunden" : "Share not found",
                de ? "Diese Freigabe gibt es nicht mehr. Bitte frage nach einem neuen Link." : "This share no longer exists. Please ask for a new link.",
                "", ""),
            _ => (
                de ? "Seite nicht gefunden" : "Page not found",
                de ? "Diese Adresse gibt es hier nicht." : "There is nothing at this address.",
                "/", de ? "Zur Startseite" : "To the start page"),
        };
        return SignInPage(context, heading, heading, line,
            href.Length == 0 ? "" : $"""<a class="mat-btn mat-btn--primary mat-btn--block" href="{href}">{E(label)}</a>""");
    }

    private static string SignInField(string id, string name, string label, string type, string attributes) => $"""
        <div class="mat-field"><label class="mat-label" for="{id}">{E(label)}</label><input class="mat-input" id="{id}" name="{name}" type="{type}" {attributes}></div>
        """;

    private static string SignInError(string? error) => string.IsNullOrWhiteSpace(error)
        ? ""
        : $"""<div class="mat-alert mat-alert--danger" role="alert">{Icon("alert")}<div class="mat-alert__body">{E(error)}</div></div>""";
}
