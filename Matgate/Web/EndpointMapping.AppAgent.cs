using System.Net.WebSockets;
using Mat.Desk.Server;
using Mat.Remote.Contracts.Desk;
using Matgate.Agent;
using Matgate.Models;
using Matgate.Services;

namespace Matgate.Web;

// The machine of a MatGate agent for an app (docs/thixgate-plan.md, "Agenten in den Apps"): what it offers, its screen and its terminals - the same
// sessions as the browser's (EndpointMapping.Agent.cs, EndpointMapping.AgentScreen.cs), but with the device token (Bearer) instead of the cookie, so
// without the Origin check. Its files are /app/api/files/{id}/… as for every file connection.
//
// Who may do what is decided as in the browser: "read only" watches the screen, a terminal and control take AccessResolver.CanUseAgentTerminal, files
// take "Connect". The agent's token and address in the network stay here.
public static partial class EndpointMapping
{
    // Apart from the rest, so that a test can serve them alone.
    public static void MapAppAgentEndpoints(this WebApplication app)
    {
        app.MapGet("/app/api/agent/{id:guid}", AppAgentAsync);
        app.Map("/app/api/agent/{id:guid}/screen", AppAgentScreenAsync);
        app.MapGet("/app/api/agent/{id:guid}/screen/clip", AppAgentClipAsync);
        app.Map("/app/api/agent/{id:guid}/terminal", AppAgentTerminalAsync);
    }

    // One thing an agent offers this user: "screen", "files" or "terminal" (a program there), in the order an app opens them.
    public sealed record AppAgentService(string Kind, string Id, string Title, bool WatchOnly = false);

    // What of the agent's plugins this user may open: the screen first, then the files, then the terminals in the agent's order.
    public static IReadOnlyList<AppAgentService> AppAgentServices(MatgateUser user, ServerEndpoint server, IEnumerable<AgentPlugin> plugins)
    {
        var everything = AccessResolver.CanUseAgentTerminal(user, server);
        var watchOnly = IsReadOnlyFor(user, server);
        var services = new List<AppAgentService>();
        foreach (var plugin in plugins)
        {
            switch (plugin.Kind)
            {
                case "screen" when everything || watchOnly:
                    services.Add(new AppAgentService("screen", plugin.Id, plugin.Title, watchOnly));
                    break;
                case "files" when AppLibrary.CanUse(user, server):
                    services.Add(new AppAgentService("files", plugin.Id, plugin.Title));
                    break;
                case "terminal" when everything:
                    services.Add(new AppAgentService("terminal", plugin.Id, plugin.Title));
                    break;
            }
        }

        string[] order = ["screen", "files", "terminal"];
        return [.. services.OrderBy(service => Array.IndexOf(order, service.Kind))];
    }

    // The agent connection of the request's device token, or the status to answer with.
    private static async Task<(MatgateUser? User, AppDevice? Device, ServerEndpoint? Server, int Status)> RequireAppAgentAsync(Guid id, HttpContext context, JsonDataStore store, AppDeviceStore devices)
    {
        var (user, device) = await AppUserAsync(context, store, devices);
        if (user is null || device is null)
        {
            return (null, null, null, StatusCodes.Status401Unauthorized);
        }

        // Through its tunnel, if it has one.
        var stored = await store.FindServerByIdAsync(id, context.RequestAborted);
        if (stored is null || !AppLibrary.CanOpenAgent(user, stored))
        {
            return (user, device, null, StatusCodes.Status404NotFound);
        }

        return (user, device, await ResolveServerForUserAsync(id, user, context, store) ?? stored, StatusCodes.Status200OK);
    }

    // Whether the agent answers, what the machine is and what of it this user may open. "offline" says why: "notConnected" (it connects itself and does
    // not right now) or "unreachable".
    private static async Task<IResult> AppAgentAsync(Guid id, HttpContext context, JsonDataStore store, AppDeviceStore devices, AgentClientPool agents)
    {
        var (user, _, server, status) = await RequireAppAgentAsync(id, context, store, devices);
        if (server is null)
        {
            return Results.StatusCode(status);
        }

        context.Response.Headers.CacheControl = "no-store";
        try
        {
            var hello = (await agents.GetAsync(server, context.RequestAborted)).Hello;
            await RememberAgentPlatformAsync(store, server, hello, context.RequestAborted);
            return Results.Json(new
            {
                online = true,
                name = hello.Name,
                machine = hello.Machine,
                os = hello.Os,
                platform = hello.Platform,
                version = hello.Version,
                services = AppAgentServices(user!, server, hello.Plugins),
            }, AppLibrary.JsonOptions);
        }
        catch (Exception exception) when (exception is InvalidOperationException or TimeoutException)
        {
            AppLog(context).LogInformation("App agent {Server}: {Message}", server.Name, exception.Message);
            return Results.Json(new
            {
                online = false,
                offline = string.IsNullOrWhiteSpace(server.Host) ? "notConnected" : "unreachable",
                services = Array.Empty<AppAgentService>(),
            }, AppLibrary.JsonOptions);
        }
    }

    // The agent's screen in the app's own picture (picture=tiles, the default, or h264). "session" is MatGate's, as for a session of its own engine:
    // screen.ready says it, and the clip address takes it.
    private static async Task AppAgentScreenAsync(Guid id, HttpContext context, JsonDataStore store, AppDeviceStore devices, AgentClientPool agents)
    {
        var (user, device, server, status) = await RequireAppAgentAsync(id, context, store, devices);
        if (server is null || !context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = server is null ? status : StatusCodes.Status400BadRequest;
            return;
        }

        var watchOnly = IsReadOnlyFor(user!, server);
        var picture = context.Request.Query["picture"].ToString() is { Length: > 0 } wanted ? wanted : DeskApi.PictureTiles;
        if (!(watchOnly || CanUseAgentTerminal(user!, server)) || picture is not (DeskApi.PictureTiles or DeskApi.PictureH264))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        await AppAgentSessionAsync(id, "screen", watchOnly, user!, device!, server, context, store,
            socket => ServeAgentScreenAsync(socket, server, Guid.NewGuid().ToString("N"), watchOnly, context, agents, picture));
    }

    // A file copied on the machine ("session" of screen.ready, "token" and index of screen.clip): not for somebody who may only watch.
    private static async Task AppAgentClipAsync(Guid id, HttpContext context, JsonDataStore store, AppDeviceStore devices, AgentClientPool agents)
    {
        var (user, _, server, status) = await RequireAppAgentAsync(id, context, store, devices);
        if (server is null || !CanUseAgentTerminal(user!, server))
        {
            context.Response.StatusCode = server is null ? status : StatusCodes.Status403Forbidden;
            return;
        }

        await SendAgentClipAsync(server, context, agents);
    }

    // A program of the agent in the app's terminal: "plugin" (AppAgentService.Id), "session" (the app's own, to come back to it), "cols", "rows".
    private static async Task AppAgentTerminalAsync(Guid id, HttpContext context, JsonDataStore store, AppDeviceStore devices, AgentClientPool agents)
    {
        var (user, device, server, status) = await RequireAppAgentAsync(id, context, store, devices);
        var session = context.Request.Query["session"].ToString();
        if (server is null || !context.WebSockets.IsWebSocketRequest || !SessionIdPattern.IsMatch(session))
        {
            context.Response.StatusCode = server is null ? status : StatusCodes.Status400BadRequest;
            return;
        }

        if (!CanUseAgentTerminal(user!, server))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        await AppAgentSessionAsync(id, "terminal", false, user!, device!, server, context, store, socket => ServeAgentTerminalAsync(socket, server, session, context, agents));
    }

    private static async Task AppAgentSessionAsync(Guid id, string what, bool watchOnly, MatgateUser user, AppDevice device, ServerEndpoint server, HttpContext context, JsonDataStore store, Func<WebSocket, Task> serve)
    {
        var log = AppLog(context);
        var started = DateTimeOffset.UtcNow;
        log.LogInformation("App agent {What} opened: {User} ({App} on {Device}) to {Server}{WatchOnly}.", what, user.UserName, device.App, device.Name, server.Name, watchOnly ? ", watching only" : "");
        try
        {
            using var socket = await context.WebSockets.AcceptWebSocketAsync(new WebSocketAcceptContext { KeepAliveInterval = TimeSpan.FromSeconds(30) });
            await RecordRecentConnectionAsync(store, user.Id, id, CancellationToken.None);
            await serve(socket);
        }
        catch (Exception exception) when (exception is WebSocketException or OperationCanceledException)
        {
        }
        finally
        {
            log.LogInformation("App agent {What} closed: {User} to {Server} after {Seconds:0}s.", what, user.UserName, server.Name, (DateTimeOffset.UtcNow - started).TotalSeconds);
        }
    }
}
