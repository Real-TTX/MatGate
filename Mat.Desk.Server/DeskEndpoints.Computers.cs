using Mat.Remote.Contracts.Desk;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Mat.Desk.Server;

// Step 14 A: the ways of the saved computers (DeskComputerPaths). Who: the account of a ThixDesk token (Bearer mgd_..., as for /app/api/desk/devices) or - where the host program
// says how (DeskServerOptions.BrowserPerson) - the person of its own browser session. No credential, a wrong or expired one: 401 (an app signs in again); the token of another app
// (ThixGate), or a browser request that changes something from another site: 403 {"error":"forbidden"}. What is checked and kept is DeskComputerBook's.
public static partial class DeskEndpoints
{
    private static void MapComputers(IEndpointRouteBuilder app)
    {
        app.MapGet(DeskComputerPaths.Computers, ComputersAsync).AllowAnonymous();
        app.MapPost(DeskComputerPaths.Import, ImportComputersAsync).AllowAnonymous();
        app.MapPut(DeskComputerPaths.Computers + "/{id}", PutComputerAsync).AllowAnonymous();
        app.MapDelete(DeskComputerPaths.Computers + "/{id}", DeleteComputerAsync).AllowAnonymous();
        app.MapPut(DeskComputerPaths.Groups + "/{id}", PutGroupAsync).AllowAnonymous();
        app.MapDelete(DeskComputerPaths.Groups + "/{id}", DeleteGroupAsync).AllowAnonymous();
        app.MapPut(DeskComputerPaths.Profiles + "/{id}", PutProfileAsync).AllowAnonymous();
        app.MapDelete(DeskComputerPaths.Profiles + "/{id}", DeleteProfileAsync).AllowAnonymous();
    }

    private static async Task<IResult> ComputersAsync(HttpContext context, DeskService desk, DeskComputerBook book, DeskServerOptions options)
    {
        if (await OwnerAsync(context, desk, options) is not { Person: { } person })
        {
            return Refused(context);
        }

        context.Response.Headers.CacheControl = "no-store";
        return Answer(book.List(person));
    }

    private static async Task<IResult> PutComputerAsync(string id, HttpContext context, DeskService desk, DeskComputerBook book, DeskServerOptions options)
    {
        if (await OwnerAsync(context, desk, options) is not { Person: { } person })
        {
            return Refused(context);
        }

        if (!Guid.TryParse(id, out var key))
        {
            return Error(DeskComputerBook.Problem.BadRequest);
        }

        var (computer, tooLarge) = await ReadBoundedAsync<DeskSavedComputer>(context, DeskComputerLimits.MaxBodyBytes);
        return tooLarge ? TooLarge() : Answer(book.PutComputer(person, key, computer));
    }

    private static async Task<IResult> DeleteComputerAsync(string id, HttpContext context, DeskService desk, DeskComputerBook book, DeskServerOptions options)
    {
        if (await OwnerAsync(context, desk, options) is not { Person: { } person })
        {
            return Refused(context);
        }

        return Guid.TryParse(id, out var key) ? Done(book.DeleteComputer(person, key)) : Error(DeskComputerBook.Problem.UnknownComputer);
    }

    private static async Task<IResult> PutGroupAsync(string id, HttpContext context, DeskService desk, DeskComputerBook book, DeskServerOptions options)
    {
        if (await OwnerAsync(context, desk, options) is not { Person: { } person })
        {
            return Refused(context);
        }

        if (!Guid.TryParse(id, out var key))
        {
            return Error(DeskComputerBook.Problem.BadRequest);
        }

        var (group, tooLarge) = await ReadBoundedAsync<DeskComputerGroup>(context, DeskComputerLimits.MaxBodyBytes);
        return tooLarge ? TooLarge() : Answer(book.PutGroup(person, key, group));
    }

    private static async Task<IResult> DeleteGroupAsync(string id, HttpContext context, DeskService desk, DeskComputerBook book, DeskServerOptions options)
    {
        if (await OwnerAsync(context, desk, options) is not { Person: { } person })
        {
            return Refused(context);
        }

        return Guid.TryParse(id, out var key) ? Done(book.DeleteGroup(person, key)) : Error(DeskComputerBook.Problem.UnknownGroup);
    }

    private static async Task<IResult> PutProfileAsync(string id, HttpContext context, DeskService desk, DeskComputerBook book, DeskServerOptions options)
    {
        if (await OwnerAsync(context, desk, options) is not { Person: { } person })
        {
            return Refused(context);
        }

        if (!Guid.TryParse(id, out var key))
        {
            return Error(DeskComputerBook.Problem.BadRequest);
        }

        var (profile, tooLarge) = await ReadBoundedAsync<DeskProfile>(context, DeskComputerLimits.MaxBodyBytes);
        return tooLarge ? TooLarge() : Answer(book.PutProfile(person, key, profile));
    }

    private static async Task<IResult> DeleteProfileAsync(string id, HttpContext context, DeskService desk, DeskComputerBook book, DeskServerOptions options)
    {
        if (await OwnerAsync(context, desk, options) is not { Person: { } person })
        {
            return Refused(context);
        }

        return Guid.TryParse(id, out var key) ? Done(book.DeleteProfile(person, key)) : Error(DeskComputerBook.Problem.UnknownProfile);
    }

    private static async Task<IResult> ImportComputersAsync(HttpContext context, DeskService desk, DeskComputerBook book, DeskServerOptions options)
    {
        if (await OwnerAsync(context, desk, options) is not { Person: { } person })
        {
            return Refused(context);
        }

        var (import, tooLarge) = await ReadBoundedAsync<DeskComputerImport>(context, DeskComputerLimits.MaxImportBytes);
        return tooLarge ? TooLarge() : Answer(book.Import(person, import));
    }

    // Who asks: the person of a ThixDesk token, else the one of the host program's browser session. Forbidden: a credential that counts for something else.
    private sealed record Owner(DeskPerson? Person, bool Forbidden);

    private const string ForbiddenItem = "desk.computers.forbidden";

    private static async Task<Owner> OwnerAsync(HttpContext context, DeskService desk, DeskServerOptions options)
    {
        var authorization = context.Request.Headers.Authorization.ToString();
        var address = options.ClientAddress(context);
        if (authorization.Length > 0)
        {
            var (person, _) = await desk.ViewerAsync(authorization, address, context.RequestAborted);
            if (person is not null)
            {
                return new Owner(person, false);
            }

            // A token of another app (ThixGate, MatGate on the iPhone) is a sign-in, but not for this.
            var (other, _) = await desk.ViewerAsync(authorization, address, context.RequestAborted, anyApp: true);
            return Mark(context, new Owner(null, other is not null));
        }

        if (options.BrowserPerson is null || await options.BrowserPerson(context) is not { IsEnabled: true } browser)
        {
            return new Owner(null, false);
        }

        // A change through the cookie only from a page of this server (a form of another site cannot send JSON, a script of another site has its Origin).
        if (!HttpMethods.IsGet(context.Request.Method) && !SameOrigin(context))
        {
            return Mark(context, new Owner(null, true));
        }

        return new Owner(browser, false);
    }

    private static Owner Mark(HttpContext context, Owner owner)
    {
        if (owner.Forbidden)
        {
            context.Items[ForbiddenItem] = true;
        }

        return owner;
    }

    private static bool SameOrigin(HttpContext context)
    {
        var origin = context.Request.Headers.Origin.ToString();
        return origin.Length > 0 && Uri.TryCreate(origin, UriKind.Absolute, out var uri) &&
            string.Equals(uri.Authority, context.Request.Host.Value, StringComparison.OrdinalIgnoreCase);
    }

    private static IResult Refused(HttpContext context) =>
        context.Items.ContainsKey(ForbiddenItem) ? Results.Json(new { error = "forbidden" }, statusCode: StatusCodes.Status403Forbidden) : Results.Unauthorized();

    // A body over the limit: 413 {"error":"too_large"}, read no further than the limit (DeskComputerLimits.MaxBodyBytes, MaxImportBytes).
    private static IResult TooLarge() => Results.Json(new { error = "too_large" }, statusCode: StatusCodes.Status413PayloadTooLarge);

    private static async Task<(T? Value, bool TooLarge)> ReadBoundedAsync<T>(HttpContext context, int limit)
        where T : class
    {
        if (context.Request.ContentLength > limit)
        {
            return (null, true);
        }

        if (!context.Request.HasJsonContentType())
        {
            return (null, false);
        }

        using var body = new MemoryStream();
        var chunk = new byte[16 * 1024];
        while (true)
        {
            var read = await context.Request.Body.ReadAsync(chunk, context.RequestAborted);
            if (read == 0)
            {
                break;
            }

            if (body.Length + read > limit)
            {
                return (null, true);
            }

            body.Write(chunk, 0, read);
        }

        body.Position = 0;
        try
        {
            return (await System.Text.Json.JsonSerializer.DeserializeAsync<T>(body, DeskApi.Json, context.RequestAborted), false);
        }
        catch (System.Text.Json.JsonException)
        {
            return (null, false);
        }
    }

    private static IResult Answer<T>(DeskComputerBook.Result<T> result) => result.Ok ? Results.Json(result.Value, DeskApi.Json) : Error(result.Problem);

    private static IResult Done(DeskComputerBook.Problem problem) => problem == DeskComputerBook.Problem.None ? Results.NoContent() : Error(problem);

    private static IResult Error(DeskComputerBook.Problem problem) => Results.Json(new { error = DeskComputerBook.ErrorOf(problem) }, statusCode: problem switch
    {
        DeskComputerBook.Problem.UnknownComputer or DeskComputerBook.Problem.UnknownGroup or DeskComputerBook.Problem.UnknownProfile => StatusCodes.Status404NotFound,
        DeskComputerBook.Problem.TooMany => StatusCodes.Status409Conflict,
        DeskComputerBook.Problem.NotSupported => StatusCodes.Status501NotImplemented,
        _ => StatusCodes.Status400BadRequest,
    });
}
