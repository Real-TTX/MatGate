using System.Net;
using System.Net.Http.Json;
using Mat.Desk.Server;
using Mat.Remote.Contracts.Desk;
using Matgate.Models;
using Matgate.Services;
using Matgate.Web;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using Xunit;

namespace Matgate.Desk.Tests;

// Step 16 E on a real listener: Matgate reports the feature "brand", hands out the design and the logo of a permanent link, shows /q/<code>, counts the link's connections, and a
// host of a link lands in its waiting queue (a group's: its members see it, others do not).
public sealed partial class DeskEndpointTests
{
    private DeskBrandingService Branding => _app.Services.GetRequiredService<DeskBrandingService>();

    private static byte[] LogoUpload()
    {
        using var surface = SKSurface.Create(new SKImageInfo(120, 80));
        surface.Canvas.Clear(SKColors.SteelBlue);
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 90);
        return data.ToArray();
    }

    private async Task<(string Design, DeskLinkRecord Link)> LinkAsync(string queue)
    {
        var design = Branding.SaveDesign(null, new DeskDesignInput("Hauptmarke", "Muster IT", "#9333EA", "Willkommen", null, "+49 30 1", null, "https://example.com", null, true),
            new DeskLogoUpload(LogoUpload(), "logo.png", "image/png"), false).Id!;
        var created = await Branding.CreateLinkAsync(design, queue, "Website", 20, new Uri("https://gate.example.com"));
        Assert.True(created.Ok);
        return (design, Branding.FindLink(Guid.Parse(created.Id!))!);
    }

    [Fact]
    public async Task Matgate_has_designs_the_brand_of_a_link_and_its_logo()
    {
        var info = await _http.GetFromJsonAsync<DeskInfo>(DeskApi.InfoPath, DeskApi.Json);
        Assert.Contains(DeskApi.FeatureBrand, info!.Features);

        var (design, link) = await LinkAsync(DeskQueues.Server);
        var response = await _http.GetAsync(DeskApi.BrandPath + "?code=" + link.Code);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var brand = (await response.Content.ReadFromJsonAsync<DeskBrand>(DeskApi.Json))!;
        Assert.Equal((design, 1, "Muster IT", "MatGate"), (brand.DesignId, brand.Version, brand.Name, brand.Organisation));
        Assert.Equal("#9333EA", brand.Accent!.Light);
        Assert.Equal(DeskApi.BrandLogoPath(design, 1), brand.Logo);

        var logo = await _http.GetAsync(brand.Logo);
        Assert.Equal(HttpStatusCode.OK, logo.StatusCode);
        Assert.Equal("image/png", logo.Content.Headers.ContentType!.MediaType);

        // The designs an app may give an invitation.
        var designs = await (await _http.SendAsync(Get(DeskApi.DesignsPath, Token(_anna)))).Content.ReadFromJsonAsync<DeskDesignChoice[]>(DeskApi.Json);
        Assert.Equal(design, Assert.Single(designs!).Id);

        // An app's invitation gets the default design.
        var invite = await (await _http.SendAsync(Request(HttpMethod.Post, DeskApi.InvitesPath, Token(_anna), new InviteRequest("Frau Müller")))).Content.ReadFromJsonAsync<InviteResponse>(DeskApi.Json);
        Assert.Equal(design, invite!.DesignId);
    }

    [Fact]
    public async Task The_public_page_of_a_link_shows_its_design_and_the_downloads()
    {
        var (_, link) = await LinkAsync(DeskQueues.Server);
        var page = await _http.GetAsync("/q/" + link.Code);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var html = await page.Content.ReadAsStringAsync();
        Assert.Contains("Muster IT", html);
        Assert.Contains($"/desk/quick/{link.Code}/windows", html);
        Assert.Contains($"/desk/quick/{link.Code}/macos", html);
        Assert.Contains("data-desk-q-server", html);
        Assert.Contains("tel:+49301", html);

        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync("/q/ABCDEFGHJK")).StatusCode);
        Branding.SetLinkEnabled(link.Id, false);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync("/q/" + link.Code)).StatusCode);
    }

    [Fact]
    public async Task A_host_of_a_link_lands_in_the_queue_of_its_group_and_is_counted()
    {
        var group = new UserGroup { Name = "Technik", MemberIds = [_anna.Id] };
        await _store.UpdateGroupsAsync(groups => groups.Add(group));
        var (_, link) = await LinkAsync(DeskQueues.Group(group.Id));
        _settings.Save(new DeskSettings { QuickDesk = DeskApi.QuickInvite });

        var response = await _http.SendAsync(Request(HttpMethod.Post, DeskApi.QuickPath, null, new QuickRequest("KUNDE-PC", "windows", "1.0", null, Link: link.Code)));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var quick = (await response.Content.ReadFromJsonAsync<QuickResponse>(DeskApi.Json))!;
        Assert.Equal(1, Branding.FindLink(link.Id)!.Connections);

        var (host, refused) = await ConnectAsync(DeskApi.AttachPath, quick.AttachToken);
        Assert.Null(refused);
        using var hostSocket = host!;
        await new Peer(hostSocket).HelloAsync();

        var annaToken = Token(_anna);
        await Rig.Until(() => SessionsAsync(annaToken).GetAwaiter().GetResult().Length == 1);
        Assert.Equal(link.Code, Assert.Single(await SessionsAsync(annaToken)).Link);
        Assert.Empty(await SessionsAsync(Token(_bernd)));

        // A link that is switched off registers nothing.
        Branding.SetLinkEnabled(link.Id, false);
        var off = await _http.SendAsync(Request(HttpMethod.Post, DeskApi.QuickPath, null, new QuickRequest("KUNDE-PC2", "windows", "1.0", null, Link: link.Code)));
        Assert.Equal(HttpStatusCode.Forbidden, off.StatusCode);
        Assert.Equal(1, Branding.FindLink(link.Id)!.Connections);
    }

    [Fact]
    public async Task The_pages_of_the_administrator_and_quickdesk_show_designs_links_and_queues()
    {
        var group = new UserGroup { Name = "Technik", MemberIds = [_anna.Id] };
        await _store.UpdateGroupsAsync(groups => groups.Add(group));
        var (design, link) = await LinkAsync(DeskQueues.Group(group.Id));
        var views = _app.Services.GetRequiredService<HtmlViews>();
        var context = new Microsoft.AspNetCore.Http.DefaultHttpContext { RequestServices = _app.Services };
        context.Request.Headers.AcceptLanguage = "de-DE";
        var admin = new MatgateUser { UserName = "root", IsAdmin = true };

        var designPage = views.DeskDesignPage(context, admin, Branding.FindDesign(design), null, [], 1);
        Assert.Contains("Muster IT", designPage);
        Assert.Contains("data-desk-design-preview=\"dark\"", designPage);
        Assert.Contains("enctype=\"multipart/form-data\"", designPage);
        var refused = views.DeskDesignPage(context, admin, null, new DeskDesignInput("", "", "lila", null, null, null, null, null, null, false), DeskBrandingService.Check(new DeskDesignInput("", "", "lila", null, null, null, null, null, null, false), out _), 0);
        Assert.Contains("data-desk-design-error=\"accent\"", refused);

        var linkPage = views.DeskLinkPage(context, admin, link, Branding.Designs(), [group], "https://gate.example.com", []);
        Assert.Contains("https://gate.example.com/q/" + link.Code, linkPage);
        Assert.Contains("Technik", linkPage);

        var quickPage = views.DeskQuickPage(context, _anna, new Uri("https://gate.example.com"), [], null, null, true,
            new DeskQuickChoices(Branding.Designs(), await Branding.InviteQueuesAsync(_anna)));
        Assert.Contains("data-desk-quick-design", quickPage);
        Assert.Contains(DeskQueues.Group(group.Id), quickPage);
    }

    [Theory]
    [InlineData(404, true, "Diese Freigabe gibt es nicht mehr", false)]
    [InlineData(404, false, "Diese Adresse gibt es hier nicht", true)]
    [InlineData(429, false, "Bitte warte fünf Minuten", true)]
    public void A_bare_status_is_a_page_for_a_person(int status, bool share, string sentence, bool leadsOn)
    {
        var context = new Microsoft.AspNetCore.Http.DefaultHttpContext { RequestServices = _app.Services };
        context.Request.Headers.AcceptLanguage = "de";
        context.Request.Headers.Cookie = "Matgate.Language=de";
        var page = System.Net.WebUtility.HtmlDecode(HtmlViews.StatusPage(context, status, share));
        if (HtmlViews.Language(context) == "de")
        {
            Assert.Contains(sentence, page);
        }

        Assert.Contains("mat-auth__card", page);
        Assert.Equal(leadsOn, page.Contains("mat-btn--block"));
    }
}
