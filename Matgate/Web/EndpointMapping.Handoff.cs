using Mat.Desk.Server;
using Matgate.Services;
using Microsoft.AspNetCore.Mvc;

namespace Matgate.Web;

// The way in for another program of ours (HandoffService):
//
//   POST /api/handoff                 with its key       a HandoffTicket as JSON -> { url: "/handoff/<code>" }
//   GET  /handoff/{code}              signed in          opens it, once
//   POST /admin/handoff, …/remove     admin              a new key, no key
public static partial class EndpointMapping
{
    private sealed record HandoffStarted(bool Ok, string? Error);

    private static void MapHandoffEndpoints(WebApplication app)
    {
        app.MapPost("/api/handoff", HandoffAsync).AllowAnonymous();
        app.MapGet("/handoff/{code}", HandoffOpenAsync).RequireAuthorization();
        app.MapPost("/admin/handoff", HandoffKeyAsync).RequireAuthorization();
        app.MapPost("/admin/handoff/remove", HandoffRemoveAsync).RequireAuthorization();
    }

    private static async Task<IResult> HandoffAsync(HttpContext context, HandoffService handoff)
    {
        context.Response.Headers.CacheControl = "no-store";
        var bearer = context.Request.Headers.Authorization.ToString();
        if (!bearer.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) || !handoff.IsKey(bearer[7..].Trim()))
        {
            await Task.Delay(300, context.RequestAborted);
            return Results.Json(new { error = "key" }, statusCode: StatusCodes.Status401Unauthorized);
        }

        HandoffTicket? ticket;
        try
        {
            ticket = await context.Request.ReadFromJsonAsync<HandoffTicket>(context.RequestAborted);
        }
        catch (Exception exception) when (exception is System.Text.Json.JsonException or InvalidOperationException)
        {
            ticket = null;
        }

        return ticket is not null && handoff.Keep(ticket) is { } code
            ? Results.Json(new { url = "/handoff/" + code })
            : Results.BadRequest(new { error = "ticket" });
    }

    private static async Task<IResult> HandoffOpenAsync(
        string code, HttpContext context, JsonDataStore store, [FromServices] HtmlViews views, HandoffService handoff, EphemeralServerStore ephemeral,
        DeskBrandingService branding, DeskService desk, DeskServerOptions options, IHttpClientFactory clients, ILogger<HandoffService> logger)
    {
        var user = await RequireUserAsync(context, store);
        if (user is null)
        {
            return Results.Redirect("/login?returnUrl=" + Uri.EscapeDataString("/handoff/" + code));
        }

        var de = HtmlViews.Language(context) == "de";
        IResult Say(string title, string text) => Results.Content(views.Message(context, user, title, text), "text/html");
        if (handoff.Take(code) is not { } ticket)
        {
            return Say(de ? "Abgelaufen" : "Expired", de ? "Diese Verbindung gilt nur einmal und zwei Minuten lang. Öffne sie noch einmal." : "This connection is good once and for two minutes. Open it again.");
        }

        if (ticket.Kind == HandoffTicket.RemoteDesktop)
        {
            if (!(user.IsAdmin || user.CanQuickConnect))
            {
                return Say(HtmlViews.Translate(context, "No access"), HtmlViews.Translate(context, "Quick connect is not enabled for your account."));
            }

            var server = ephemeral.Register(user, ticket.ToServer(HtmlViews.Translate(context, "Quick connect")));
            logger.LogInformation("{User} opens {Name} ({Host}), handed over", user.UserName, ticket.Name, ticket.Host);
            return Results.Redirect("/connect/" + server.Id);
        }

        if (!desk.QuickDeskAllowed)
        {
            return Say("QuickDesk", de ? "QuickDesk ist auf diesem Server ausgeschaltet (Administration › Fernwartung)." : "QuickDesk is switched off on this server (Administration > Remote maintenance).");
        }

        var address = options.PublicAddress(context);
        var (invite, problem, _) = await branding.CreateInviteAsync(user, ticket.Name, null, null, address, context.RequestAborted);
        if (invite is null)
        {
            return Say("QuickDesk", problem == QuickDeskFiles.Problem.NotHttps
                ? (de ? "QuickDesk braucht die https-Adresse dieses Servers (MAT_PUBLIC_URL)." : "QuickDesk needs the https address of this server (MAT_PUBLIC_URL).")
                : (de ? "Die Adresse dieses Servers ist zu lang für QuickDesk (MAT_PUBLIC_URL)." : "This server's address is too long for QuickDesk (MAT_PUBLIC_URL)."));
        }

        try
        {
            using var client = clients.CreateClient();
            // MatHub fetches the program, the agent starts it: then it answers
            client.Timeout = TimeSpan.FromSeconds(110);
            using var answer = await client.PostAsJsonAsync(ticket.Callback, new { program = $"{address.GetLeftPart(UriPartial.Path).TrimEnd('/')}/desk/quick/{invite.Code}/{QuickDeskFiles.Windows}" }, context.RequestAborted);
            answer.EnsureSuccessStatusCode();
            var started = await answer.Content.ReadFromJsonAsync<HandoffStarted>(context.RequestAborted);
            if (started is not { Ok: true })
            {
                return Say("QuickDesk", (de ? $"QuickDesk konnte auf {ticket.Name} nicht gestartet werden: " : $"QuickDesk could not be started on {ticket.Name}: ") + started?.Error);
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            logger.LogWarning("The program that asked for a QuickDesk ({Name}) does not answer: {Message}", ticket.Name, exception.Message);
            return Say("QuickDesk", de ? $"QuickDesk konnte auf {ticket.Name} nicht gestartet werden: MatHub antwortet nicht." : $"QuickDesk could not be started on {ticket.Name}: MatHub does not answer.");
        }

        return Results.Content(views.HandoffHelp(context, user, ticket.Name), "text/html");
    }

    private static async Task<IResult> HandoffKeyAsync(HttpContext context, JsonDataStore store, [FromServices] HtmlViews views, HandoffService handoff)
    {
        if (await RequireAdminAsync(context, store) is not { } admin)
        {
            return Results.Redirect("/forbidden");
        }

        if (!ValidateCsrf(context, await context.Request.ReadFormAsync(context.RequestAborted)))
        {
            return BadRequest(context, admin, views);
        }

        context.Response.Headers.CacheControl = "no-store";
        return Results.Content(views.HandoffKey(context, admin, handoff.NewKey()), "text/html");
    }

    private static async Task<IResult> HandoffRemoveAsync(HttpContext context, JsonDataStore store, [FromServices] HtmlViews views, HandoffService handoff)
    {
        if (await RequireAdminAsync(context, store) is not { } admin)
        {
            return Results.Redirect("/forbidden");
        }

        if (!ValidateCsrf(context, await context.Request.ReadFormAsync(context.RequestAborted)))
        {
            return BadRequest(context, admin, views);
        }

        handoff.RemoveKey();
        return Results.Redirect(EmbedAwareRedirect(context, "/admin?tab=sso"));
    }
}
