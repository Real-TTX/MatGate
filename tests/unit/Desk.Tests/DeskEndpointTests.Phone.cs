using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Mat.Desk.Server;
using Mat.Remote.Contracts.Desk;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Matgate.Desk.Tests;

// Step 17 (docs/thixdesk-plan.md): QuickDesk on the phone. A host that registers as a phone and says "viewonly" in its hello is listed so, every session with it is "view" - whatever
// the viewer asks for and whatever the host answers - and a request for control is answered by the server itself.
public sealed partial class DeskEndpointTests
{
    [Fact]
    public async Task A_phone_that_can_only_be_watched_is_listed_so_and_never_steered()
    {
        var invite = (await (await _http.SendAsync(Request(HttpMethod.Post, DeskApi.InvitesPath, Token(_anna), new InviteRequest(null)))).Content.ReadFromJsonAsync<InviteResponse>(DeskApi.Json))!;
        var registration = await _http.SendAsync(Request(HttpMethod.Post, DeskApi.QuickPath, null, new QuickRequest("Annas iPhone", DeskApi.OsIos, "0.1.0", invite.Code, Device: DeskDevices.Phone)));
        var quick = (await registration.Content.ReadFromJsonAsync<QuickResponse>(DeskApi.Json))!;
        var (hostSocket, _) = await ConnectAsync(DeskApi.AttachPath, quick.AttachToken);
        using var hostOwner = hostSocket!;
        var host = new Peer(hostSocket!);
        await host.SendAsync("hello", new JsonObject
        {
            ["name"] = "Annas iPhone",
            ["version"] = "0.1.0",
            ["os"] = "iOS 18.2",
            ["platform"] = "ios-arm64",
            ["autoUpdate"] = false,
            ["canUpdate"] = false,
            ["plugins"] = new JsonArray(new JsonObject { ["id"] = "screen", ["kind"] = "screen", ["title"] = "Bildschirm" }),
            ["deskFeatures"] = new JsonArray(DeskApi.HostFeatureViewMode, DeskApi.HostFeatureViewOnly),
        });
        await Rig.Until(() => _app.Services.GetRequiredService<DeskRegistry>().Find(quick.DeskId) is { IsConnected: true });

        var entry = (await SessionsAsync(Token(_anna))).Single();
        Assert.Equal((DeskApi.OsIos, DeskDevices.Phone, true, true), (entry.Os, entry.Device, entry.ViewOnly, entry.ViewMode));

        // The viewer asks for control: the host is asked about watching, and the session is "view" even when the host answers "control".
        var (viewerSocket, _) = await ConnectAsync(DeskApi.ScreenPath(quick.DeskId) + "?session=phone-session-1&picture=h264&mode=control", Token(_anna));
        using var viewerOwner = viewerSocket!;
        var viewer = new Peer(viewerSocket!);
        await viewer.SendAsync(DeskOps.Hello);
        var hello = await host.ExpectAsync(DeskOps.Hello);
        Assert.Equal(DeskModes.View, hello.Text("mode"));

        await host.SendAsync(DeskOps.Accepted, new JsonObject { ["session"] = "phone-session-1", ["mode"] = DeskModes.Control });
        Assert.Equal(DeskModes.View, (await viewer.ExpectAsync(DeskOps.Accepted)).Text("mode"));
        var open = await host.ExpectAsync("screen.open");
        Assert.True(open.Bool("viewOnly"));

        // Asking for control is answered by the server: unsupported, still watching.
        await viewer.SendAsync(DeskOps.RequestControl);
        var mode = await viewer.NextAsync();
        while (mode is not null && !(mode.Op == DeskOps.Mode && mode.Text("reason") == DeskModeReasons.Unsupported))
        {
            Assert.False(mode.Op == DeskOps.Mode && mode.Text("mode") == DeskModes.Control);
            mode = await viewer.NextAsync();
        }

        Assert.Equal(DeskModes.View, mode!.Text("mode"));
    }

    [Fact]
    public void A_device_that_is_no_phone_or_tablet_is_a_pc_and_the_app_link_carries_the_files_code()
    {
        Assert.Equal((DeskDevices.Phone, DeskDevices.Tablet, DeskDevices.Pc, DeskDevices.Pc, DeskDevices.Pc), (DeskDevices.Normalize(" Phone"), DeskDevices.Normalize("tablet"), DeskDevices.Normalize(null), DeskDevices.Normalize("toaster"), DeskDevices.Normalize("pc")));
        var server = new Uri("https://desk.example.com/");
        Assert.Equal("quickdesk://open/" + QuickDeskFiles.Code(server, "K7Q2"), QuickDeskFiles.AppLink(server, "K7Q2"));
        Assert.Equal("QuickDesk_" + QuickDeskFiles.AppLink(server, "K7Q2M8PX4R", link: true)["quickdesk://open/".Length..] + ".exe", QuickDeskFiles.FileName(server, "K7Q2M8PX4R", QuickDeskFiles.Windows, link: true));
    }
}
