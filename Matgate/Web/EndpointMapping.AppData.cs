using System.Collections.Concurrent;
using System.Security.Claims;
using System.Security.Cryptography;
using Mat.Desk.Server;
using Matgate.Models;
using Matgate.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace Matgate.Web;

// Databases and websites for an app (MatGate on iPhone and iPad), the way the browser has them - the login stays on MatGate:
//
// - Databases: /app/api/db/{id}/… are the database browser's own endpoints (EndpointMapping.Database.cs) for the device token
//   instead of the cookie: databases, objects, rows, table, query, cancel. A connection without a stored login answers 401 with
//   `needsLogin` - the app asks and sends it with every request (X-Matgate-Db-User / X-Matgate-Db-Password), as the page does;
//   MatGate keeps it nowhere. "Nur lesen" holds as in the browser (DatabaseGateway refuses what writes).
// - Websites: POST /app/api/website/{id}/open hands out an address the app's web view opens once. With host names for websites
//   (MATGATE_WEBSITE_HOST) that is the website's own address with its ticket (WebsiteSiteService), as for a browser tab. Without,
//   it is /app/website/enter?t=…: a ticket for one minute and one use that signs that web view in to THIS website only - a
//   cookie whose session reaches nothing but /website/{id}/… (UseAppWebsiteScope) and ends with the device, the user or after
//   eight hours. A page under a path runs under MatGate's own address; the scope is what keeps it away from the rest of MatGate.
public static partial class EndpointMapping
{
    private const string AppDataUserKey = "Matgate.AppDataUser";
    private const string AppWebsiteClaim = "matgate:app-website";
    private const string AppDeviceClaim = "matgate:app-device";
    private static readonly TimeSpan AppWebsiteTicketLife = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan AppWebsiteSessionLife = TimeSpan.FromHours(8);
    private static readonly ConcurrentDictionary<string, AppWebsiteTicket> AppWebsiteTickets = new(StringComparer.Ordinal);

    private sealed record AppWebsiteTicket(Guid UserId, Guid DeviceId, Guid ServerId, DateTimeOffset Until);

    private static void MapAppDataEndpoints(WebApplication app)
    {
        app.MapGet("/app/api/db/{id:guid}/databases", (Guid id, HttpContext context, JsonDataStore store, AppDeviceStore devices) =>
            AppDatabaseAsync(id, context, store, devices, () => DatabaseListAsync(id, context, store)));
        app.MapGet("/app/api/db/{id:guid}/objects", (Guid id, HttpContext context, JsonDataStore store, AppDeviceStore devices) =>
            AppDatabaseAsync(id, context, store, devices, () => DatabaseObjectsAsync(id, context, store)));
        app.MapGet("/app/api/db/{id:guid}/rows", (Guid id, HttpContext context, JsonDataStore store, AppDeviceStore devices) =>
            AppDatabaseAsync(id, context, store, devices, () => DatabaseRowsAsync(id, context, store)));
        app.MapGet("/app/api/db/{id:guid}/table", (Guid id, HttpContext context, JsonDataStore store, AppDeviceStore devices) =>
            AppDatabaseAsync(id, context, store, devices, () => DatabaseTableAsync(id, context, store)));
        app.MapPost("/app/api/db/{id:guid}/query", (Guid id, HttpContext context, JsonDataStore store, AppDeviceStore devices) =>
            AppDatabaseAsync(id, context, store, devices, () => DatabaseQueryAsync(id, context, store)));
        app.MapPost("/app/api/db/{id:guid}/cancel", (Guid id, HttpContext context, JsonDataStore store, AppDeviceStore devices) =>
            AppDatabaseAsync(id, context, store, devices, () => DatabaseCancelAsync(id, context, store)));
        app.MapPost("/app/api/website/{id:guid}/open", AppWebsiteOpenAsync);
        app.MapGet("/app/website/enter", AppWebsiteEnterAsync);
    }

    // The user an app's database or file request came with (set by AppDatabaseAsync and AppFilesAsync), or null for the browser's own.
    private static MatgateUser? AppDataUser(HttpContext context) =>
        context.Items.TryGetValue(AppDataUserKey, out var value) ? value as MatgateUser : null;

    private static async Task<IResult> AppDatabaseAsync(Guid id, HttpContext context, JsonDataStore store, AppDeviceStore devices, Func<Task<IResult>> work)
    {
        var (user, device) = await AppUserAsync(context, store, devices);
        if (user is null || device is null)
        {
            // Without `needsLogin`: the app reads this 401 as "signed out of MatGate", the other as "the database asks".
            return Results.Unauthorized();
        }

        context.Items[AppDataUserKey] = user;
        var stored = await store.FindServerByIdAsync(id, context.RequestAborted);
        if (stored is not null && context.Request.Path.Value?.EndsWith("/query", StringComparison.Ordinal) == true)
        {
            AppLog(context).LogInformation("App database query: {User} ({App} on {Device}) on {Server}{ReadOnly}.",
                user.UserName, device.App, device.Name, stored.Name, IsReadOnlyFor(user, stored) ? ", read only" : "");
        }

        return await work();
    }

    // Where the app's web view goes for this website: {"url": "…"} - or {"available": false, "reason": …} when MatGate shows it in a
    // remote browser (the browser farm), or it is a browser tab without a website of its own; the app says so then.
    private static async Task<IResult> AppWebsiteOpenAsync(Guid id, HttpContext context, JsonDataStore store, AppDeviceStore devices, WebsiteSiteService sites)
    {
        var (user, device) = await AppUserAsync(context, store, devices);
        if (user is null || device is null)
        {
            return Results.Unauthorized();
        }

        var server = await ResolveServerForUserAsync(id, user, context, store);
        if (server is null || !server.IsEnabled || !CanAccessServer(user, server) || !ServerEndpoint.IsWebsiteProtocol(server.Protocol))
        {
            return Results.NotFound();
        }

        if (server.WebsiteRenderMode != WebsiteRenderMode.Native)
        {
            return Results.Json(new { available = false, reason = "remoteBrowser" });
        }

        var start = WebsiteSiteService.StartUri(server);
        if (start is null)
        {
            return Results.Json(new { available = false, reason = "noAddress" });
        }

        AppLog(context).LogInformation("App website opened: {User} ({App} on {Device}) to {Server} ({Url}).",
            user.UserName, device.App, device.Name, server.Name, start.GetLeftPart(UriPartial.Authority));

        // A website under a host name of its own, as a browser tab gets it.
        if (WebsiteSiteService.Available && !server.WebsitePathMode)
        {
            var site = sites.Open(user.Id, server, start);
            site.ShellOrigin = context.Request.Scheme + "://" + context.Request.Host;
            return Results.Json(new
            {
                available = true,
                url = WebsiteSiteService.EnterAddress(context, site, start.PathAndQuery + start.Fragment),
                address = start.AbsoluteUri,
            });
        }

        // Under MatGate's path: a ticket for the web view's sign-in to this website only.
        foreach (var old in AppWebsiteTickets.Where(entry => entry.Value.Until < DateTimeOffset.UtcNow).ToList())
        {
            AppWebsiteTickets.TryRemove(old.Key, out _);
        }

        var ticket = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        AppWebsiteTickets[ticket] = new AppWebsiteTicket(user.Id, device.Id, server.Id, DateTimeOffset.UtcNow + AppWebsiteTicketLife);
        return Results.Json(new
        {
            available = true,
            url = context.Request.Scheme + "://" + context.Request.Host + "/app/website/enter?t=" + ticket,
            address = start.AbsoluteUri,
        });
    }

    // The web view comes with its ticket: signed in to that one website, and on to it.
    private static async Task<IResult> AppWebsiteEnterAsync(HttpContext context, JsonDataStore store, AppDeviceStore devices)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!AppWebsiteTickets.TryRemove(context.Request.Query["t"].ToString(), out var ticket) || ticket.Until < DateTimeOffset.UtcNow)
        {
            return AppWebsiteDenied(context);
        }

        var user = await store.FindUserByIdAsync(ticket.UserId, context.RequestAborted);
        var server = await store.FindServerByIdAsync(ticket.ServerId, context.RequestAborted);
        if (user is not { IsEnabled: true }
            || server is null
            || !server.IsEnabled
            || !CanAccessServer(user, server)
            || !devices.ForUser(user.Id).Any(device => device.Id == ticket.DeviceId))
        {
            return AppWebsiteDenied(context);
        }

        var principal = BuildPrincipal(user, Convert.ToHexString(RandomNumberGenerator.GetBytes(16)), user.PreferredLanguage, user.PreferredTheme, false);
        ((ClaimsIdentity)principal.Identity!).AddClaims([
            new Claim(AppWebsiteClaim, server.Id.ToString()),
            new Claim(AppDeviceClaim, ticket.DeviceId.ToString()),
        ]);
        await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal, new AuthenticationProperties
        {
            IsPersistent = false,
            AllowRefresh = false,
            ExpiresUtc = DateTimeOffset.UtcNow + AppWebsiteSessionLife,
        });
        // Straight to a tab of its own: without one the page's script makes one up - and where crypto.randomUUID is missing (a MatGate on
        // http is no secure context) that is no GUID, which no route of /website/{id}/{tabId:guid}/… takes.
        return Results.Redirect($"/website/{server.Id}/{Guid.NewGuid()}/proxy/");
    }

    // A web view signed in for one website reaches that website and nothing else of MatGate; it ends with its device.
    public static void UseAppWebsiteScope(this WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            var scope = context.User.FindFirstValue(AppWebsiteClaim);
            if (scope is null)
            {
                await next();
                return;
            }

            var path = context.Request.Path.Value ?? "";
            var prefix = "/website/" + scope;
            var inScope = path.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase) || path.Equals(prefix, StringComparison.OrdinalIgnoreCase);
            var alive = Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId)
                && Guid.TryParse(context.User.FindFirstValue(AppDeviceClaim), out var deviceId)
                && context.RequestServices.GetRequiredService<AppDeviceStore>().ForUser(userId).Any(device => device.Id == deviceId);
            if (!alive)
            {
                await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            }

            if (!inScope || !alive)
            {
                await AppWebsiteDenied(context).ExecuteAsync(context);
                return;
            }

            await next();
        });
    }

    private static IResult AppWebsiteDenied(HttpContext context)
    {
        var german = HtmlViews.Language(context) == "de";
        var text = german
            ? "Diese Seite gehört nicht zu der Website, die MatGate hier geöffnet hat – oder sie ist abgelaufen. Öffne die Website in der App noch einmal."
            : "This page is not part of the website MatGate opened here, or it has expired. Open the website in the app once more.";
        return Results.Content(
            "<!doctype html><html><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width, initial-scale=1\"><title>MatGate</title>"
            + "<style>body{margin:0;min-height:100vh;display:grid;place-items:center;font:16px/1.5 system-ui,sans-serif;background:#f4f5f7;color:#1d2330}"
            + "p{max-width:28rem;margin:1.5rem;text-align:center}@media(prefers-color-scheme:dark){body{background:#15181d;color:#e6e8eb}}</style></head>"
            + "<body><p>" + System.Net.WebUtility.HtmlEncode(text) + "</p></body></html>",
            "text/html; charset=utf-8",
            statusCode: StatusCodes.Status403Forbidden);
    }
}
