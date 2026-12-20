using Mat.Desk.Server;
using Mat.Remote.Contracts.Desk;
using Matgate.Models;
using Matgate.Services;
using SkiaSharp;
using Xunit;

namespace Matgate.Desk.Tests;

// Step 16 E: Matgate's designs, permanent links and waiting queues (DeskBrandingService) without a listener - the rules of a design, the logo, the contrast, the links and their
// counters, the queues of a person and the invitations of the page "QuickDesk erstellen".
public sealed class DeskBrandingServiceTests : IDisposable
{
    private static readonly Uri Https = new("https://gate.example.com");

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "matgate-brand-" + Guid.NewGuid().ToString("N"));
    private readonly JsonDataStore _data;
    private readonly DeskJsonStore _deskStore;
    private readonly DeskSettingsStore _settings;
    private readonly DeskRegistry _registry;
    private readonly DeskBrandingService _branding;

    public DeskBrandingServiceTests()
    {
        Directory.CreateDirectory(_folder);
        _data = Stores.DataStore(_folder);
        _deskStore = new DeskJsonStore(_folder);
        _settings = new DeskSettingsStore(_deskStore);
        _registry = new DeskRegistry(_deskStore);
        _branding = New();
    }

    private DeskBrandingService New() =>
        new(new DeskBrandingStore(_folder), _data, _settings, new DeskServerOptions { DefaultName = "MatGate" }, _registry);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static DeskDesignInput Input(string name = "Hauptmarke", string? accent = "#9333EA", bool isDefault = false) =>
        new(name, "Muster IT", accent, "Willkommen", "Absatz eins\n\n\n\nAbsatz zwei", "+49 30 123456", "support@example.com", "https://example.com/hilfe", "Bitte nur annehmen, wenn Sie angerufen haben.", isDefault);

    private string Design(string name = "Hauptmarke", bool isDefault = false) => _branding.SaveDesign(null, Input(name, isDefault: isDefault), null, false).Id!;

    private static byte[] Png(int width, int height, SKEncodedImageFormat format = SKEncodedImageFormat.Png)
    {
        using var surface = SKSurface.Create(new SKImageInfo(width, height));
        surface.Canvas.Clear(SKColors.OrangeRed);
        using var image = surface.Snapshot();
        using var data = image.Encode(format, 90);
        return data.ToArray();
    }

    [Fact]
    public void A_design_keeps_the_rules_of_its_fields()
    {
        var errors = DeskBrandingService.Check(new DeskDesignInput(" ", null, "lila", new string('x', 201), new string('y', 501), "anrufen", "kein@", "http://example.com", new string('z', 201), false), out _);
        Assert.Equal(
            ["internalName", "displayName", "accent", "welcome", "note", "questionNote", "phone", "email", "web"],
            errors.Select(error => error.Field).ToArray());

        Assert.Empty(DeskBrandingService.Check(Input(), out var clean));
        Assert.Equal("Absatz eins\n\nAbsatz zwei", clean.Note);
        Assert.Equal("#9333EA", clean.Accent);

        // Nothing is saved while a field is wrong.
        var result = _branding.SaveDesign(null, Input() with { DisplayName = "" }, null, false);
        Assert.False(result.Ok);
        Assert.Empty(_branding.Designs());
    }

    [Fact]
    public void The_first_design_is_the_default_and_every_change_counts_its_version_up()
    {
        var first = Design("A");
        var second = Design("B");
        Assert.True(_branding.FindDesign(first)!.IsDefault);
        Assert.False(_branding.FindDesign(second)!.IsDefault);
        Assert.Equal(32, first.Length);
        Assert.True(DeskApi.IsDesignId(first));

        var changed = _branding.SaveDesign(second, Input("B2", isDefault: true), null, false);
        Assert.True(changed.Ok);
        Assert.Equal(2, _branding.FindDesign(second)!.Version);
        Assert.Equal(second, Assert.Single(_branding.Designs(), design => design.IsDefault).Id);
        Assert.Equal(second, _branding.Designs()[0].Id);

        Assert.True(_branding.MakeDefault(first));
        Assert.True(_branding.FindDesign(first)!.IsDefault);
        Assert.False(_branding.MakeDefault("nope"));

        // Kept on disk: a new service (a restart) reads the same.
        var again = New();
        Assert.Equal(["A", "B2"], again.Designs().Select(design => design.InternalName).ToArray());
    }

    [Fact]
    public async Task A_design_that_a_link_uses_is_not_deleted_and_the_default_moves_on()
    {
        var first = Design("A");
        var second = Design("B");
        var link = await _branding.CreateLinkAsync(first, DeskQueues.Server, "Website", 20, Https);
        Assert.True(link.Ok);
        Assert.False(_branding.DeleteDesign(first).Ok);

        Assert.True(_branding.DeleteLink(Guid.Parse(link.Id!)));
        Assert.True(_branding.DeleteDesign(first).Ok);
        Assert.Null(_branding.FindDesign(first));
        Assert.True(_branding.FindDesign(second)!.IsDefault);
    }

    [Fact]
    public async Task The_logo_is_drawn_anew_as_a_square_png_and_svg_is_refused()
    {
        var made = DeskLogoImages.Make(Png(600, 300));
        Assert.NotNull(made.Png);
        Assert.True(made.Png!.AsSpan().StartsWith(DeskBrandLimits.PngSignature));
        Assert.True(made.Png.Length <= DeskBrandLimits.LogoMaxBytes);
        using (var bitmap = SKBitmap.Decode(made.Png))
        {
            Assert.Equal((DeskBrandLimits.LogoSize, DeskBrandLimits.LogoSize), (bitmap.Width, bitmap.Height));
            // Fitted and centred: the top row is transparent (the picture is wider than high).
            Assert.Equal(0, bitmap.GetPixel(128, 2).Alpha);
            Assert.NotEqual(0, bitmap.GetPixel(128, 128).Alpha);
        }

        Assert.NotNull(DeskLogoImages.Make(Png(40, 40, SKEncodedImageFormat.Jpeg)).Png);
        Assert.Null(DeskLogoImages.Make("<svg xmlns=\"http://www.w3.org/2000/svg\"/>"u8.ToArray()).Png);
        Assert.Null(DeskLogoImages.Make(Png(40, 40), "logo.svg").Png);
        Assert.Null(DeskLogoImages.Make([1, 2, 3, 4]).Png);
        Assert.Null(DeskLogoImages.Make([]).Png);

        // Through the service: the library gets the PNG of the current version only.
        var id = _branding.SaveDesign(null, Input(), new DeskLogoUpload(Png(300, 300), "logo.png", "image/png"), false).Id!;
        var brand = (await _branding.BrandAsync(id, CancellationToken.None))!;
        Assert.Equal(DeskApi.BrandLogoPath(id, 1), brand.Logo);
        Assert.NotNull(await _branding.LogoAsync(id, 1, CancellationToken.None));
        _branding.SaveDesign(id, Input(), null, removeLogo: false);
        Assert.Null(await _branding.LogoAsync(id, 1, CancellationToken.None));
        Assert.NotNull(await _branding.LogoAsync(id, 2, CancellationToken.None));
        _branding.SaveDesign(id, Input(), null, removeLogo: true);
        Assert.Null(await _branding.LogoAsync(id, 3, CancellationToken.None));
        Assert.Null((await _branding.BrandAsync(id, CancellationToken.None))!.Logo);

        var refused = _branding.SaveDesign(null, Input("C"), new DeskLogoUpload("<svg/>"u8.ToArray(), "x.svg", "image/svg+xml"), false);
        Assert.Equal("logo", Assert.Single(refused.Errors).Field);
    }

    [Fact]
    public void The_accent_is_fitted_to_light_and_dark()
    {
        var purple = DeskBrandColours.Of("#9333ea")!;
        Assert.Equal("#9333EA", purple.Chosen);
        Assert.Equal("#9333EA", purple.Light);

        var yellow = DeskBrandColours.Of("#FFFF00")!;
        Assert.True(yellow.Adjusted);
        Assert.Equal("#FFFF00", yellow.Dark);
        Assert.True(DeskBrandColours.Contrast(yellow.Light, DeskBrandColours.LightSurface) >= 3);

        var navy = DeskBrandColours.Of("#000080")!;
        Assert.True(DeskBrandColours.Contrast(navy.Dark, DeskBrandColours.DarkSurface) >= 3);
        Assert.Null(DeskBrandColours.Of("purple"));
    }

    [Fact]
    public void The_text_on_an_accent_is_black_or_white_whichever_reads_better()
    {
        Assert.Equal("#000000", DeskBrandColours.OnAccent("#F5C400"));
        Assert.Equal("#000000", DeskBrandColours.OnAccent("#FFFF00"));
        Assert.Equal("#FFFFFF", DeskBrandColours.OnAccent("#9333EA"));
        Assert.Equal("#FFFFFF", DeskBrandColours.OnAccent("#000080"));
    }

    [Fact]
    public async Task A_link_needs_an_https_address_a_design_and_a_queue_that_exists()
    {
        var design = Design();
        Assert.Equal("address", Assert.Single((await _branding.CreateLinkAsync(design, DeskQueues.Server, null, 20, new Uri("http://gate.example.com"))).Errors).Field);
        Assert.Equal("address", Assert.Single((await _branding.CreateLinkAsync(design, DeskQueues.Server, null, 20, new Uri("https://" + new string('a', 150) + ".example.com"))).Errors).Field);
        Assert.Equal("designId", Assert.Single((await _branding.CreateLinkAsync("nope", DeskQueues.Server, null, 20, Https)).Errors).Field);
        Assert.Equal("queue", Assert.Single((await _branding.CreateLinkAsync(design, "elsewhere", null, 20, Https)).Errors).Field);
        Assert.Equal("queue", Assert.Single((await _branding.CreateLinkAsync(design, DeskQueues.Group(Guid.NewGuid()), null, 20, Https)).Errors).Field);

        var group = new UserGroup { Name = "Technik" };
        await _data.UpdateGroupsAsync(groups => groups.Add(group));
        var created = await _branding.CreateLinkAsync(design, DeskQueues.Group(group.Id), "  Signatur‮ ", 999, Https);
        Assert.True(created.Ok);
        var link = _branding.FindLink(Guid.Parse(created.Id!))!;
        Assert.True(DeskApi.IsQuickLinkCode(link.Code));
        Assert.Equal("Signatur", link.Note);
        Assert.Equal(DeskBrandingService.MaxHostsLimit, link.MaxHosts);

        // What the library is told.
        var told = (await _branding.FindLinkAsync(link.Code, CancellationToken.None))!;
        Assert.Equal((design, DeskQueues.Group(group.Id), true, false), (told.DesignId, told.QueueId, told.Enabled, told.Blocked));
        Assert.Null(await _branding.FindLinkAsync("ABCDEFGHJK", CancellationToken.None));

        // Regenerate: the old code is void, the counters stay.
        await _branding.LinkUsedAsync(link.Code, DeskLinkUse.Download, CancellationToken.None);
        var old = link.Code;
        var code = _branding.RegenerateLink(link.Id)!;
        Assert.NotEqual(old, code);
        Assert.Null(await _branding.FindLinkAsync(old, CancellationToken.None));
        Assert.Equal(1, _branding.FindLink(link.Id)!.Downloads);

        // Switched off: told so, and the public page has nothing.
        Assert.NotNull(_branding.PublicLink(code));
        Assert.True(_branding.SetLinkEnabled(link.Id, false));
        Assert.False((await _branding.FindLinkAsync(code, CancellationToken.None))!.Enabled);
        Assert.Null(_branding.PublicLink(code));

        var updated = await _branding.UpdateLinkAsync(link.Id, design, DeskQueues.Server, "Website", true, 5);
        Assert.True(updated.Ok);
        Assert.Equal((DeskQueues.Server, "Website", true, 5), (_branding.FindLink(link.Id)!.Queue, _branding.FindLink(link.Id)!.Note, _branding.FindLink(link.Id)!.Enabled, _branding.FindLink(link.Id)!.MaxHosts));
    }

    [Fact]
    public async Task The_counters_of_a_link_count_downloads_and_connections()
    {
        var design = Design();
        var link = _branding.FindLink(Guid.Parse((await _branding.CreateLinkAsync(design, DeskQueues.Server, null, 20, Https)).Id!))!;
        Assert.Null(link.LastUsed);
        await _branding.LinkUsedAsync(link.Code, DeskLinkUse.Download, CancellationToken.None);
        await _branding.LinkUsedAsync(link.Code, DeskLinkUse.Download, CancellationToken.None);
        await _branding.LinkUsedAsync(link.Code, DeskLinkUse.Connection, CancellationToken.None);
        await _branding.LinkUsedAsync("ZZZZZZZZZZ", DeskLinkUse.Connection, CancellationToken.None);
        var counted = New().FindLink(link.Id)!;
        Assert.Equal((2, 1), (counted.Downloads, counted.Connections));
        Assert.NotNull(counted.LastUsed);
    }

    [Fact]
    public void The_public_page_shows_the_design_and_nothing_while_quickdesk_is_off()
    {
        var design = _branding.SaveDesign(null, Input(accent: "#FFFF00"), null, false).Id!;
        var code = _branding.FindLink(Guid.Parse(_branding.CreateLinkAsync(design, DeskQueues.Server, null, 20, Https).GetAwaiter().GetResult().Id!))!.Code;
        var page = _branding.PublicLink(code.ToLowerInvariant())!;
        Assert.Equal(("Muster IT", "MatGate", "#FFFF00"), (page.DisplayName, page.Organisation, page.Accent!.Chosen));
        Assert.True(page.Accent.Adjusted);
        Assert.Null(page.Logo);
        Assert.Null(_branding.PublicLink("nothing"));

        _settings.Save(new DeskSettings { QuickDesk = DeskApi.QuickOff, DisplayName = "Support Muster" });
        Assert.Null(_branding.PublicLink(code));
        _settings.Save(new DeskSettings { QuickDesk = DeskApi.QuickInvite, DisplayName = "Support Muster" });
        Assert.Equal("Support Muster", _branding.PublicLink(code)!.Organisation);
    }

    [Fact]
    public void A_person_sees_the_queue_of_the_server_and_of_their_groups()
    {
        var plain = Rig.User("plain");
        var seesAll = Rig.User("chef", seesAll: true);
        var admin = Rig.User("root", admin: true);
        var member = new UserGroup { Name = "Technik", MemberIds = [plain.Id] };
        var other = new UserGroup { Name = "Vertrieb" };
        UserGroup[] groups = [member, other];

        Assert.Equal([DeskQueues.Group(member.Id)], DeskBrandingService.QueuesOf(plain, groups).ToArray());
        Assert.Equal([DeskQueues.Server], DeskBrandingService.QueuesOf(seesAll, groups).ToArray());
        Assert.Equal(
            new[] { DeskQueues.Server, DeskQueues.Group(member.Id), DeskQueues.Group(other.Id) }.Order(),
            DeskBrandingService.QueuesOf(admin, groups).Order());

        Assert.Equal(member.Id, DeskQueues.GroupOf(DeskQueues.Group(member.Id)));
        Assert.Null(DeskQueues.GroupOf(DeskQueues.Server));
        Assert.False(DeskQueues.IsValid("group-xyz"));
    }

    [Fact]
    public void The_server_queue_has_its_own_right_and_seeing_all_sessions_no_longer_implies_it()
    {
        UserGroup[] groups = [];
        var seesOnly = Rig.User("chef", seesAll: true);
        seesOnly.CanServeServerQueue = false;
        var serves = Rig.User("helfer");
        serves.CanServeServerQueue = true;
        var admin = Rig.User("root", admin: true);
        admin.CanServeServerQueue = false;

        Assert.Empty(DeskBrandingService.QueuesOf(seesOnly, groups));
        Assert.Equal([DeskQueues.Server], DeskBrandingService.QueuesOf(serves, groups).ToArray());
        Assert.Equal([DeskQueues.Server], DeskBrandingService.QueuesOf(admin, groups).ToArray());

        // Who only sees all sessions still sees the server queue's hosts (and needs their password); who only serves the queue is in it but does not see all sessions.
        var seesOnlyPerson = MatgateDeskDirectory.PersonOf(seesOnly) with { Queues = DeskBrandingService.QueuesOf(seesOnly, groups) };
        var servesPerson = MatgateDeskDirectory.PersonOf(serves) with { Queues = DeskBrandingService.QueuesOf(serves, groups) };
        Assert.Equal((true, false), (seesOnlyPerson.SeesAllSessions, seesOnlyPerson.Queues.Contains(DeskQueues.Server)));
        Assert.Equal((false, true), (servesPerson.SeesAllSessions, servesPerson.Queues.Contains(DeskQueues.Server)));
    }

    [Fact]
    public void A_user_stored_before_the_queue_right_keeps_what_seeing_all_sessions_gave_them()
    {
        var options = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
        var legacySeesAll = System.Text.Json.JsonSerializer.Deserialize<MatgateUser>("""{"userName":"chef","canSeeAllDesk":true}""", options)!;
        var legacyPlain = System.Text.Json.JsonSerializer.Deserialize<MatgateUser>("""{"userName":"plain","canSeeAllDesk":false}""", options)!;
        var unticked = System.Text.Json.JsonSerializer.Deserialize<MatgateUser>("""{"userName":"chef","canSeeAllDesk":true,"canServeServerQueue":false}""", options)!;

        Assert.Equal((null, true), (legacySeesAll.CanServeServerQueue, legacySeesAll.ServesServerQueue));
        Assert.Equal([DeskQueues.Server], DeskBrandingService.QueuesOf(legacySeesAll, []).ToArray());
        Assert.False(legacyPlain.ServesServerQueue);
        Assert.False(unticked.ServesServerQueue);
        Assert.Empty(DeskBrandingService.QueuesOf(unticked, []));

        // Written again, the stored value is kept as it is (null stays null), the computed one is not written.
        var written = System.Text.Json.JsonSerializer.Serialize(legacySeesAll, options);
        Assert.DoesNotContain("servesServerQueue", written);
        Assert.True(System.Text.Json.JsonSerializer.Deserialize<MatgateUser>(written, options)!.ServesServerQueue);
    }

    [Fact]
    public async Task An_invitation_of_the_page_takes_a_design_and_a_queue_the_person_may_choose()
    {
        var anna = Rig.User("anna");
        var mine = new UserGroup { Name = "Technik", MemberIds = [anna.Id] };
        var notMine = new UserGroup { Name = "Vertrieb" };
        await _data.UpdateGroupsAsync(groups =>
        {
            groups.Add(mine);
            groups.Add(notMine);
        });

        // No design yet: an invitation as before (no design, only the own list).
        var (plain, _, _) = await _branding.CreateInviteAsync(anna, "Frau Müller", null, null, Https);
        Assert.Equal((null, null), (plain!.QueueId, plain.DesignId));

        var design = Design("A");
        var other = Design("B");
        var (withDefault, _, _) = await _branding.CreateInviteAsync(anna, null, "", DeskQueues.Group(mine.Id), Https);
        Assert.Equal((DeskQueues.Group(mine.Id), design), (withDefault!.QueueId, withDefault.DesignId));
        var (chosen, _, _) = await _branding.CreateInviteAsync(anna, null, other, DeskQueues.Server, Https);
        Assert.Equal((DeskQueues.Server, other), (chosen!.QueueId, chosen.DesignId));
        Assert.Equal(chosen.Code, _registry.FindInvite(chosen.Code)!.Code);

        Assert.True((await _branding.CreateInviteAsync(anna, null, null, DeskQueues.Group(notMine.Id), Https)).BadChoice);
        Assert.True((await _branding.CreateInviteAsync(anna, null, "nope", null, Https)).BadChoice);
        Assert.Equal(QuickDeskFiles.Problem.NotHttps, (await _branding.CreateInviteAsync(anna, null, null, null, new Uri("http://gate.example.com"))).Problem);

        // An app's invitation (IDeskBranding): the own list, the default design or the one asked for.
        var person = Rig.Person(anna);
        Assert.Equal(new DeskInviteBranding(null, design), await _branding.InviteBrandingAsync(person, null, CancellationToken.None));
        Assert.Equal(new DeskInviteBranding(null, other), await _branding.InviteBrandingAsync(person, other, CancellationToken.None));
        Assert.Null(await _branding.InviteBrandingAsync(person, "nope", CancellationToken.None));
        var choices = await _branding.DesignsForAsync(person, CancellationToken.None);
        Assert.Equal([(design, "A", true), (other, "B", false)], choices.Select(choice => (choice.Id, choice.Name, choice.IsDefault)).ToArray());
    }
}
