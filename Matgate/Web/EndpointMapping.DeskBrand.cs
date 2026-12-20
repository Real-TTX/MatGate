using Mat.Desk.Server;
using Matgate.Models;
using Matgate.Services;
using Microsoft.AspNetCore.Mvc;

namespace Matgate.Web;

// Step 16 E (docs/thixdesk-plan.md): the designs of QuickDesk and the permanent links of this server, kept by its administrator (Administration -> Remote maintenance), and the public
// page of a link. Only requests in and answers out - the rules are DeskBrandingService's.
//
//   GET  /admin/desk/designs/new, /admin/desk/designs/{id}           admin   the page of a design
//   POST /admin/desk/designs, /admin/desk/designs/{id}               admin   make / change a design (multipart: the logo)
//   POST /admin/desk/designs/{id}/default, .../delete                admin
//   GET  /admin/desk/links/new, /admin/desk/links/{id}               admin   the page of a permanent link
//   POST /admin/desk/links, /admin/desk/links/{id}                   admin   make / change a link
//   POST /admin/desk/links/{id}/enable, .../regenerate, .../delete   admin
//   GET  /q/{code}                                                   anonymous  the public page of a link: QuickDesk in its design for Windows and Mac (404 page; 30 a minute for an address)
public static partial class EndpointMapping
{
    // The public page of a link: its own throttle (a page view must not use up the downloads or the design requests of the same address).
    public sealed class DeskLinkPageLimiter()
    {
        public const int PerMinute = 30;

        private readonly DeskQuickLimiter _limiter = new(null, PerMinute);

        public bool TryAcquire(string address) => _limiter.TryAcquire(address);
    }

    private static void MapDeskBrandEndpoints(WebApplication app)
    {
        app.MapGet("/admin/desk/designs/new", DeskDesignNewAsync).RequireAuthorization();
        app.MapGet("/admin/desk/designs/{id}", DeskDesignEditAsync).RequireAuthorization();
        app.MapPost("/admin/desk/designs", (HttpContext context, JsonDataStore store, HtmlViews views, DeskBrandingService branding) => DeskDesignSaveAsync(null, context, store, views, branding)).RequireAuthorization();
        app.MapPost("/admin/desk/designs/{id}", (string id, HttpContext context, JsonDataStore store, HtmlViews views, DeskBrandingService branding) => DeskDesignSaveAsync(id, context, store, views, branding)).RequireAuthorization();
        app.MapPost("/admin/desk/designs/{id}/default", DeskDesignDefaultAsync).RequireAuthorization();
        app.MapPost("/admin/desk/designs/{id}/delete", DeskDesignDeleteAsync).RequireAuthorization();
        app.MapGet("/admin/desk/links/new", DeskLinkNewAsync).RequireAuthorization();
        app.MapGet("/admin/desk/links/{id:guid}", DeskLinkEditAsync).RequireAuthorization();
        app.MapPost("/admin/desk/links", (HttpContext context, JsonDataStore store, HtmlViews views, DeskBrandingService branding, DeskServerOptions options) => DeskLinkSaveAsync(null, context, store, views, branding, options)).RequireAuthorization();
        app.MapPost("/admin/desk/links/{id:guid}", (Guid id, HttpContext context, JsonDataStore store, HtmlViews views, DeskBrandingService branding, DeskServerOptions options) => DeskLinkSaveAsync(id, context, store, views, branding, options)).RequireAuthorization();
        app.MapPost("/admin/desk/links/{id:guid}/enable", DeskLinkEnableAsync).RequireAuthorization();
        app.MapPost("/admin/desk/links/{id:guid}/regenerate", DeskLinkRegenerateAsync).RequireAuthorization();
        app.MapPost("/admin/desk/links/{id:guid}/delete", DeskLinkDeleteAsync).RequireAuthorization();
        app.MapGet("/q/{code}", DeskLinkPublicAsync).AllowAnonymous();
    }

    // What Administration -> Remote maintenance shows of the designs and links.
    internal static async Task<DeskBrandingAdminData> DeskBrandingAdminDataAsync(HttpContext context, DeskBrandingService branding, JsonDataStore store) =>
        new(branding.Designs(), branding.Links(), await store.GetGroupsAsync(context.RequestAborted), PublicBase(context));

    private static string PublicBase(HttpContext context) =>
        context.RequestServices.GetRequiredService<DeskServerOptions>().PublicAddress(context).GetLeftPart(UriPartial.Path).TrimEnd('/');

    private static async Task<IResult> DeskDesignNewAsync(HttpContext context, JsonDataStore store, [FromServices] HtmlViews views)
    {
        var user = await RequireAdminAsync(context, store);
        return user is null ? Results.Redirect("/forbidden") : Results.Content(views.DeskDesignPage(context, user, null, null, [], 0), "text/html");
    }

    private static async Task<IResult> DeskDesignEditAsync(string id, HttpContext context, JsonDataStore store, [FromServices] HtmlViews views, DeskBrandingService branding)
    {
        var user = await RequireAdminAsync(context, store);
        if (user is null)
        {
            return Results.Redirect("/forbidden");
        }

        return branding.FindDesign(id) is { } design
            ? Results.Content(views.DeskDesignPage(context, user, design, null, [], branding.Links().Count(link => link.DesignId == design.Id)), "text/html")
            : Results.NotFound();
    }

    private static async Task<IResult> DeskDesignSaveAsync(string? id, HttpContext context, JsonDataStore store, HtmlViews views, DeskBrandingService branding)
    {
        var user = await RequireAdminAsync(context, store);
        if (user is null)
        {
            return Results.Redirect("/forbidden");
        }

        var form = await context.Request.ReadFormAsync(context.RequestAborted);
        if (!ValidateCsrf(context, form))
        {
            return BadRequest(context, user, views);
        }

        var input = new DeskDesignInput(
            form["internalName"].ToString(),
            form["displayName"].ToString(),
            form["accent"].ToString(),
            form["welcome"].ToString(),
            form["note"].ToString(),
            form["phone"].ToString(),
            form["email"].ToString(),
            form["web"].ToString(),
            form["questionNote"].ToString(),
            form["isDefault"].ToString() == "on");
        DeskLogoUpload? logo = null;
        if (form.Files.GetFile("logo") is { Length: > 0 } file)
        {
            if (file.Length > DeskLogoImages.MaxUploadBytes)
            {
                logo = new DeskLogoUpload(new byte[DeskLogoImages.MaxUploadBytes + 1], file.FileName, file.ContentType);
            }
            else
            {
                using var buffer = new MemoryStream();
                await file.CopyToAsync(buffer, context.RequestAborted);
                logo = new DeskLogoUpload(buffer.ToArray(), file.FileName, file.ContentType);
            }
        }

        var result = branding.SaveDesign(id, input, logo, form["removeLogo"].ToString() == "on");
        if (result.Ok)
        {
            return Results.Redirect(EmbedAwareRedirect(context, "/admin/desk/designs/" + result.Id));
        }

        var design = id is null ? null : branding.FindDesign(id);
        if (id is not null && design is null)
        {
            return Results.NotFound();
        }

        return Results.Content(views.DeskDesignPage(context, user, design, input, result.Errors, design is null ? 0 : branding.Links().Count(link => link.DesignId == design.Id)), "text/html", statusCode: StatusCodes.Status400BadRequest);
    }

    private static async Task<IResult> DeskDesignDefaultAsync(string id, HttpContext context, JsonDataStore store, HtmlViews views, DeskBrandingService branding)
    {
        if (await AdminFormAsync(context, store, views) is { } refused)
        {
            return refused;
        }

        branding.MakeDefault(id);
        return Results.Redirect(EmbedAwareRedirect(context, "/admin?tab=desk"));
    }

    private static async Task<IResult> DeskDesignDeleteAsync(string id, HttpContext context, JsonDataStore store, HtmlViews views, DeskBrandingService branding)
    {
        if (await AdminFormAsync(context, store, views) is { } refused)
        {
            return refused;
        }

        var result = branding.DeleteDesign(id);
        if (result.Ok || branding.FindDesign(id) is not { } design)
        {
            return Results.Redirect(EmbedAwareRedirect(context, "/admin?tab=desk"));
        }

        var user = (await RequireAdminAsync(context, store))!;
        return Results.Content(views.DeskDesignPage(context, user, design, null, result.Errors, branding.Links().Count(link => link.DesignId == design.Id)), "text/html", statusCode: StatusCodes.Status409Conflict);
    }

    private static async Task<IResult> DeskLinkNewAsync(HttpContext context, JsonDataStore store, [FromServices] HtmlViews views, DeskBrandingService branding)
    {
        var user = await RequireAdminAsync(context, store);
        if (user is null)
        {
            return Results.Redirect("/forbidden");
        }

        return Results.Content(views.DeskLinkPage(context, user, null, branding.Designs(), await store.GetGroupsAsync(context.RequestAborted), PublicBase(context), []), "text/html");
    }

    private static async Task<IResult> DeskLinkEditAsync(Guid id, HttpContext context, JsonDataStore store, [FromServices] HtmlViews views, DeskBrandingService branding)
    {
        var user = await RequireAdminAsync(context, store);
        if (user is null)
        {
            return Results.Redirect("/forbidden");
        }

        return branding.FindLink(id) is { } link
            ? Results.Content(views.DeskLinkPage(context, user, link, branding.Designs(), await store.GetGroupsAsync(context.RequestAborted), PublicBase(context), []), "text/html")
            : Results.NotFound();
    }

    private static async Task<IResult> DeskLinkSaveAsync(Guid? id, HttpContext context, JsonDataStore store, HtmlViews views, DeskBrandingService branding, DeskServerOptions options)
    {
        var user = await RequireAdminAsync(context, store);
        if (user is null)
        {
            return Results.Redirect("/forbidden");
        }

        var form = await context.Request.ReadFormAsync(context.RequestAborted);
        if (!ValidateCsrf(context, form))
        {
            return BadRequest(context, user, views);
        }

        var maxHosts = int.TryParse(form["maxHosts"], out var hosts) ? hosts : Mat.Remote.Contracts.Desk.DeskApi.QuickLinkMaxHosts;
        var result = id is { } existing
            ? await branding.UpdateLinkAsync(existing, form["designId"].ToString(), form["queue"].ToString(), form["note"].ToString(), form["enabled"].ToString() == "on", maxHosts, context.RequestAborted)
            : await branding.CreateLinkAsync(form["designId"].ToString(), form["queue"].ToString(), form["note"].ToString(), maxHosts, options.PublicAddress(context), context.RequestAborted);
        if (result.Ok)
        {
            return Results.Redirect(EmbedAwareRedirect(context, "/admin/desk/links/" + result.Id));
        }

        var link = id is { } known ? branding.FindLink(known) : null;
        return Results.Content(
            views.DeskLinkPage(context, user, link, branding.Designs(), await store.GetGroupsAsync(context.RequestAborted), PublicBase(context), result.Errors),
            "text/html",
            statusCode: StatusCodes.Status400BadRequest);
    }

    private static async Task<IResult> DeskLinkEnableAsync(Guid id, HttpContext context, JsonDataStore store, HtmlViews views, DeskBrandingService branding)
    {
        if (await AdminFormAsync(context, store, views) is { } refused)
        {
            return refused;
        }

        var form = await context.Request.ReadFormAsync(context.RequestAborted);
        return branding.SetLinkEnabled(id, form["enabled"].ToString() == "on")
            ? Results.Redirect(EmbedAwareRedirect(context, "/admin/desk/links/" + id))
            : Results.NotFound();
    }

    private static async Task<IResult> DeskLinkRegenerateAsync(Guid id, HttpContext context, JsonDataStore store, HtmlViews views, DeskBrandingService branding)
    {
        if (await AdminFormAsync(context, store, views) is { } refused)
        {
            return refused;
        }

        return branding.RegenerateLink(id) is not null
            ? Results.Redirect(EmbedAwareRedirect(context, "/admin/desk/links/" + id))
            : Results.NotFound();
    }

    private static async Task<IResult> DeskLinkDeleteAsync(Guid id, HttpContext context, JsonDataStore store, HtmlViews views, DeskBrandingService branding)
    {
        if (await AdminFormAsync(context, store, views) is { } refused)
        {
            return refused;
        }

        branding.DeleteLink(id);
        return Results.Redirect(EmbedAwareRedirect(context, "/admin?tab=desk"));
    }

    // An administrator's form with its token, or the answer that refuses it.
    private static async Task<IResult?> AdminFormAsync(HttpContext context, JsonDataStore store, HtmlViews views)
    {
        var user = await RequireAdminAsync(context, store);
        if (user is null)
        {
            return Results.Redirect("/forbidden");
        }

        var form = await context.Request.ReadFormAsync(context.RequestAborted);
        return ValidateCsrf(context, form) ? null : BadRequest(context, user, views);
    }

    // /q/<code>: anybody, no sign-in. An unknown, switched-off or design-less link (and QuickDesk off on the server) gets the same page with 404.
    private static async Task<IResult> DeskLinkPublicAsync(string code, HttpContext context, [FromServices] HtmlViews views, DeskBrandingService branding, DeskLinkPageLimiter limiter, DeskServerOptions options)
    {
        var server = options.PublicAddress(context).Host;
        if (!limiter.TryAcquire(options.ClientAddress(context)))
        {
            context.Response.Headers.RetryAfter = "60";
            return Results.Text("Too many requests. Try again in a minute.", "text/plain", System.Text.Encoding.UTF8, StatusCodes.Status429TooManyRequests);
        }

        var link = branding.PublicLink(code);
        if (link is null)
        {
            await Task.Delay(300, context.RequestAborted);
        }

        return Results.Content(views.DeskLinkPublicPage(context, link, server, options.PublicAddress(context)), "text/html", System.Text.Encoding.UTF8, link is null ? StatusCodes.Status404NotFound : StatusCodes.Status200OK);
    }
}
