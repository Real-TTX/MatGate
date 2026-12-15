using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mat.Remote.Contracts.Desk;
using Matgate.Agent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Mat.Desk.Server.Tests;

// Step 16 A (docs/thixdesk-plan.md): a host program with designs, permanent links and waiting queues (MatDesk from 16 B) - the library's rules on a real listener: the feature "brand",
// GET /app/api/desk/quick/brand, the logo, the download of a permanent link (the field "l"), a host that registers with a link, invitations with a design, and who sees and reaches
// the waiting hosts of a queue.
public sealed class DeskBrandingTests : IAsyncLifetime
{
    private const string Redirect = "http://127.0.0.1:50123/callback";

    // Two organisations: Anna and Carl in "org-a", Bob in "org-b"; Dora in none; Lead sees all sessions.
    private static readonly DeskPerson Anna = new(Guid.Parse("00000000-0000-0000-0000-00000000000a"), "anna", "Anna A", true, false) { Queues = new HashSet<string> { "org-a" } };
    private static readonly DeskPerson Carl = new(Guid.Parse("00000000-0000-0000-0000-00000000000c"), "carl", "Carl A", true, false) { Queues = new HashSet<string> { "org-a" } };
    private static readonly DeskPerson Bob = new(Guid.Parse("00000000-0000-0000-0000-00000000000b"), "bob", "Bob B", true, false) { Queues = new HashSet<string> { "org-b" } };
    private static readonly DeskPerson Dora = new(Guid.Parse("00000000-0000-0000-0000-00000000000d"), "dora", "Dora", true, false);
    private static readonly DeskPerson Lead = new(Guid.Parse("00000000-0000-0000-0000-00000000000e"), "lead", "Lead", true, SeesAllSessions: true);

    private const string LinkA = "ABCDEFGHJK";
    private const string LinkOff = "ABCDEFGHJM";
    private const string LinkBlocked = "ABCDEFGHJN";

    private readonly MemoryDesk _memory = new();
    private readonly MemoryBranding _branding = new();
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "desk-branding-" + Guid.NewGuid().ToString("N"));
    private readonly byte[] _exe = [.. "MZ"u8.ToArray(), .. RandomNumberGenerator.GetBytes(2000)];
    private readonly List<ClientWebSocket> _sockets = [];
    private WebApplication _app = null!;
    private HttpClient _http = null!;
    private Uri _base = null!;

    public async Task InitializeAsync()
    {
        var release = Path.Combine(_folder, "release");
        Directory.CreateDirectory(release);
        File.WriteAllBytes(Path.Combine(release, "QuickDesk.exe"), _exe);
        WriteManifest("2.0.0");

        _branding.Links[LinkA] = new DeskQuickLink(LinkA, "design-a") { QueueId = "org-a" };
        _branding.Links[LinkOff] = new DeskQuickLink(LinkOff, "design-a") { QueueId = "org-a", Enabled = false };
        _branding.Links[LinkBlocked] = new DeskQuickLink(LinkBlocked, "design-a") { QueueId = "org-a", Blocked = true };
        _branding.Designs["design-a"] = new DeskBrand("design-a", 3, "Muster‮ IT")
        {
            Accent = new DeskBrandAccent("#9333ea", "nonsense"),
            Welcome = "Willkommen bei Muster IT",
            Note = "Erste Zeile\r\n\r\n\r\n\r\nZweite Zeile",
            Contact = new DeskBrandContact("+49 (30) 123-45", "support@muster.de", "http://muster.de"),
            QuestionNote = "Wir fragen immer vorher.",
            Logo = "yes",
            Organisation = "Muster GmbH",
        };
        _branding.Logos[("design-a", 3)] = [.. DeskBrandLimits.PngSignature.ToArray(), 1, 2, 3];
        _branding.DesignQueue["design-a"] = "org-a";
        _branding.QueueOf[Anna.Id] = "org-a";
        _branding.QueueOf[Carl.Id] = "org-a";
        _branding.QueueOf[Bob.Id] = "org-b";

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton<IDeskStore>(_memory);
        builder.Services.AddSingleton<IDeskAudit>(_memory);
        builder.Services.AddSingleton<IDeskDirectory>(new QueueDirectory([Anna, Carl, Bob, Dora, Lead]));
        builder.Services.AddSingleton<IDeskBranding>(_branding);
        builder.Services.AddDeskServer(options =>
        {
            options.Kind = DeskApi.KindMatDesk;
            options.QuickDeskFeed = release;
            options.QuickDeskCacheFolder = Path.Combine(_folder, "cache");
            options.QuickDeskCacheSeconds = 0;
        });
        _app = builder.Build();
        _app.UseWebSockets();
        _app.MapDeskApi();
        await _app.StartAsync();
        _base = new Uri(_app.Urls.First());
        _http = new HttpClient { BaseAddress = _base };
    }

    public async Task DisposeAsync()
    {
        foreach (var socket in _sockets)
        {
            socket.Dispose();
        }

        _http.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private void WriteManifest(string version) =>
        File.WriteAllText(
            Path.Combine(_folder, "release", "quickdesk.json"),
            new JsonObject
            {
                ["version"] = version,
                ["windows"] = new JsonObject { ["file"] = "QuickDesk.exe", ["sha256"] = Convert.ToHexString(SHA256.HashData(_exe)), ["size"] = _exe.Length },
            }.ToJsonString());

    private string Token(DeskPerson person)
    {
        var devices = _app.Services.GetRequiredService<AppDeviceStore>();
        var verifier = AppDeviceStore.Base64Url(RandomNumberGenerator.GetBytes(32));
        var challenge = AppDeviceStore.Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var now = DateTimeOffset.UtcNow;
        var code = devices.CreateCode(person.Id, DeskService.App, "TEST-PC", Redirect, challenge, now);
        return devices.AddDevice(devices.RedeemCode(code, verifier, Redirect, now)!, "127.0.0.1", now).Token;
    }

    private static async Task<string?> ErrorOf(HttpResponseMessage response) => (await response.Content.ReadFromJsonAsync<JsonObject>())?["error"]?.GetValue<string>();

    private Task<HttpResponseMessage> RegisterAsync(QuickRequest request) => _http.PostAsJsonAsync(DeskApi.QuickPath, request, DeskApi.Json);

    // A host that registered with this request and is connected (its hello said).
    private async Task<string> ConnectAsync(QuickRequest request)
    {
        var response = await RegisterAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var registered = (await response.Content.ReadFromJsonAsync<QuickResponse>(DeskApi.Json))!;
        var socket = new ClientWebSocket();
        _sockets.Add(socket);
        socket.Options.SetRequestHeader("Authorization", "Bearer " + registered.AttachToken);
        await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{_base.Port}{DeskApi.AttachPath}"), CancellationToken.None);
        await AgentWire.SendAsync(socket, new AgentFrame
        {
            Kind = "evt",
            Op = "hello",
            Data = new JsonObject { ["name"] = request.Name, ["version"] = "test", ["machine"] = request.Name, ["user"] = "kunde", ["os"] = "windows" },
        }, CancellationToken.None);
        var registry = _app.Services.GetRequiredService<DeskRegistry>();
        var deadline = DateTime.UtcNow.AddSeconds(8);
        while (registry.Find(registered.DeskId) is not { IsConnected: true } && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }

        return registered.DeskId;
    }

    private async Task<string> InviteAsync(DeskPerson person, string? designId = null)
    {
        var response = await _http.SendAsync(new HttpRequestMessage(HttpMethod.Post, DeskApi.InvitesPath)
        {
            Headers = { { "Authorization", "Bearer " + Token(person) } },
            Content = JsonContent.Create(new InviteRequest("Kunde", designId), options: DeskApi.Json),
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<InviteResponse>(DeskApi.Json))!.Code;
    }

    [Fact]
    public async Task The_server_names_the_feature_brand_only_with_a_host_program_that_has_designs()
    {
        var info = await _http.GetFromJsonAsync<DeskInfo>(DeskApi.InfoPath, DeskApi.Json);
        Assert.Contains(DeskApi.FeatureBrand, info!.Features);

        // The default of the library knows nothing: no feature, no designs, no links.
        var none = new DeskNoBranding();
        Assert.False(((IDeskBranding)none).Supported);
        Assert.Null(await ((IDeskBranding)none).FindLinkAsync(LinkA, CancellationToken.None));
        Assert.Equal(DeskInviteBranding.None, await ((IDeskBranding)none).InviteBrandingAsync(Anna, null, CancellationToken.None));
        Assert.Null(await ((IDeskBranding)none).InviteBrandingAsync(Anna, "design-a", CancellationToken.None));
    }

    [Fact]
    public async Task The_design_of_a_link_or_an_invitation_is_handed_out_held_to_its_rules()
    {
        var response = await _http.GetAsync($"{DeskApi.BrandPath}?code={LinkA.ToLowerInvariant()}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var json = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        var brand = json.Deserialize<DeskBrand>(DeskApi.Json)!;

        Assert.Equal(("design-a", 3, "Muster IT", "Muster GmbH"), (brand.DesignId, brand.Version, brand.Name, brand.Organisation));
        // A colour that is none is left out, a web address that is not https too, the note keeps one empty line at most; the logo is the server's own address.
        Assert.Equal(("#9333EA", null), (brand.Accent!.Light, brand.Accent.Dark));
        Assert.Equal(("+49 (30) 123-45", "support@muster.de", null), (brand.Contact!.Phone, brand.Contact.Email, brand.Contact.Web));
        Assert.Equal("Erste Zeile\n\nZweite Zeile", brand.Note);
        Assert.Equal(DeskApi.BrandLogoPath("design-a", 3), brand.Logo);
        Assert.Equal("/desk/quick/brand/design-a/3.png", (string?)json["logo"]);
        Assert.NotNull(json["questionNote"]);
        Assert.Null(json["contact"]!["web"]);

        // An invitation of Anna gets the design of her organisation.
        var invite = await InviteAsync(Anna, "design-a");
        Assert.Equal("design-a", (await _http.GetFromJsonAsync<DeskBrand>($"{DeskApi.BrandPath}?code={invite}", DeskApi.Json))!.DesignId);
    }

    [Fact]
    public async Task An_unknown_switched_off_or_blocked_code_and_one_without_a_design_have_no_design()
    {
        // Bob's organisation has no design: his invitation carries none.
        var plain = await InviteAsync(Bob);
        foreach (var code in new[] { "ZZZZ", "ZZZZZZZZZZ", LinkOff, LinkBlocked, plain, "" })
        {
            var response = await _http.GetAsync($"{DeskApi.BrandPath}?code={code}");
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        // A blocked organisation: its invitations have no design either.
        var anna = await InviteAsync(Anna, "design-a");
        _branding.BlockedQueues.Add("org-a");
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync($"{DeskApi.BrandPath}?code={anna}")).StatusCode);
    }

    [Fact]
    public async Task Asking_for_designs_is_slowed_for_an_address()
    {
        for (var count = 0; count < DeskBrandLimiter.PerMinute; count++)
        {
            Assert.NotEqual(HttpStatusCode.TooManyRequests, (await _http.GetAsync($"{DeskApi.BrandPath}?code=ZZZZ")).StatusCode);
        }

        var tooMany = await _http.GetAsync($"{DeskApi.BrandPath}?code={LinkA}");
        Assert.Equal(HttpStatusCode.TooManyRequests, tooMany.StatusCode);
        Assert.Equal("60", tooMany.Headers.RetryAfter?.Delta?.TotalSeconds.ToString());

        // The downloads of the same address are counted apart.
        Assert.Equal(HttpStatusCode.OK, (await _http.GetAsync($"/desk/quick/{LinkA}/windows")).StatusCode);
    }

    [Fact]
    public async Task The_logo_is_a_png_cached_for_good_and_nothing_else_goes_out_under_its_address()
    {
        var logo = await _http.GetAsync(DeskApi.BrandLogoPath("design-a", 3));
        Assert.Equal(HttpStatusCode.OK, logo.StatusCode);
        Assert.Equal("image/png", logo.Content.Headers.ContentType?.MediaType);
        Assert.Equal("public, max-age=31536000, immutable", logo.Headers.CacheControl?.ToString());
        Assert.Equal(_branding.Logos[("design-a", 3)], await logo.Content.ReadAsByteArrayAsync());

        // Another version, another design, a version that is no number, and bytes that are no PNG or too big: not found.
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync(DeskApi.BrandLogoPath("design-a", 2))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync(DeskApi.BrandLogoPath("design-b", 3))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync("/desk/quick/brand/design-a/x.png")).StatusCode);
        _branding.Logos[("design-a", 4)] = "<svg/>"u8.ToArray();
        _branding.Logos[("design-a", 5)] = [.. DeskBrandLimits.PngSignature.ToArray(), .. new byte[DeskBrandLimits.LogoMaxBytes]];
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync(DeskApi.BrandLogoPath("design-a", 4))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync(DeskApi.BrandLogoPath("design-a", 5))).StatusCode);
    }

    [Fact]
    public async Task The_download_of_a_permanent_link_carries_its_code_in_the_field_l()
    {
        var response = await _http.GetAsync($"/desk/quick/{LinkA.ToLowerInvariant()}/windows");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var name = response.Content.Headers.ContentDisposition!.FileName!.Trim('"');
        Assert.Equal(QuickDeskFiles.FileName(_base, LinkA, QuickDeskFiles.Windows, link: true), name);

        var encoded = name[QuickDeskFiles.Prefix.Length..^".exe".Length].Replace('-', '+').Replace('_', '/');
        var json = JsonNode.Parse(Convert.FromBase64String(encoded.PadRight(encoded.Length + ((4 - (encoded.Length % 4)) % 4), '=')))!.AsObject();
        Assert.Equal((1, LinkA), (json["v"]!.GetValue<int>(), json["l"]!.GetValue<string>()));
        // Step 16 E: the host program hears of the download (its counters).
        Assert.Contains((LinkA, DeskLinkUse.Download), _branding.Used);
        Assert.False(json.ContainsKey("i"));

        // Switched off: unknown; blocked: refused.
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync($"/desk/quick/{LinkOff}/windows")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _http.GetAsync($"/desk/quick/{LinkBlocked}/windows")).StatusCode);
    }

    [Fact]
    public async Task A_permanent_link_is_not_handed_out_with_a_QuickDesk_that_does_not_read_it()
    {
        _app.Services.GetRequiredService<DeskServerOptions>().QuickLinkMinVersion = "2.1";
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await _http.GetAsync($"/desk/quick/{LinkA}/windows")).StatusCode);
        // An invitation is handed out as always.
        Assert.Equal(HttpStatusCode.OK, (await _http.GetAsync($"/desk/quick/{await InviteAsync(Anna)}/windows")).StatusCode);

        WriteManifest("2.1.0-beta");
        Assert.Equal(HttpStatusCode.OK, (await _http.GetAsync($"/desk/quick/{LinkA}/windows")).StatusCode);
        Assert.True(QuickDeskFiles.ReadsLinks("2.10.0", "2.9"));
        Assert.False(QuickDeskFiles.ReadsLinks("nonsense", "2.9"));
        Assert.True(QuickDeskFiles.ReadsLinks("nonsense", null));
    }

    [Fact]
    public async Task A_host_registers_with_a_permanent_link_like_with_an_invitation()
    {
        var settings = _app.Services.GetRequiredService<DeskSettingsStore>();
        settings.Save(DeskApi.QuickInvite, null);

        var withLink = await RegisterAsync(new QuickRequest("KUNDE-PC", "windows", "1.0", null, Link: LinkA.ToLowerInvariant()));
        Assert.Equal(HttpStatusCode.OK, withLink.StatusCode);
        var host = _app.Services.GetRequiredService<DeskRegistry>().Find((await withLink.Content.ReadFromJsonAsync<QuickResponse>(DeskApi.Json))!.DeskId)!;
        Assert.Equal((LinkA, "org-a", "design-a", (Guid?)null, (string?)null), (host.QuickLink, host.QueueId, host.DesignId, host.InviteOwnerId, host.Invite));
        // Step 16 E: the host program hears of the connection (its counters).
        Assert.Equal([(LinkA, DeskLinkUse.Connection)], _branding.Used);

        // In the field of the invitation it counts the same.
        Assert.Equal(HttpStatusCode.OK, (await RegisterAsync(new QuickRequest("KUNDE-PC", "windows", "1.0", LinkA))).StatusCode);
        Assert.Equal("invite_unknown", await ErrorOf(await RegisterAsync(new QuickRequest("KUNDE-PC", "windows", "1.0", null, Link: LinkOff))));
        Assert.Equal("invite_unknown", await ErrorOf(await RegisterAsync(new QuickRequest("KUNDE-PC", "windows", "1.0", null, Link: "ZZZZZZZZZZ"))));
        var blocked = await RegisterAsync(new QuickRequest("KUNDE-PC", "windows", "1.0", null, Link: LinkBlocked));
        Assert.Equal((HttpStatusCode.Forbidden, QuickErrors.OrganisationBlocked), (blocked.StatusCode, await ErrorOf(blocked)));

        // The invitation of a blocked organisation is refused the same way.
        var invite = await InviteAsync(Anna);
        _branding.BlockedQueues.Add("org-a");
        Assert.Equal(QuickErrors.OrganisationBlocked, await ErrorOf(await RegisterAsync(new QuickRequest("KUNDE-PC", "windows", "1.0", invite))));

        settings.Save(DeskApi.QuickOff, null);
        Assert.Equal("quickdesk_off", await ErrorOf(await RegisterAsync(new QuickRequest("KUNDE-PC", "windows", "1.0", null, Link: LinkA))));
    }

    [Fact]
    public async Task An_invitation_takes_a_design_of_the_persons_organisation_and_lands_in_its_queue()
    {
        var token = Token(Anna);
        var response = await _http.SendAsync(new HttpRequestMessage(HttpMethod.Post, DeskApi.InvitesPath)
        {
            Headers = { { "Authorization", "Bearer " + token } },
            Content = JsonContent.Create(new InviteRequest("Frau Müller", "design-a"), options: DeskApi.Json),
        });
        var created = (await response.Content.ReadFromJsonAsync<InviteResponse>(DeskApi.Json))!;
        Assert.Equal("design-a", created.DesignId);
        var stored = Assert.Single(_memory.Invites);
        Assert.Equal(("org-a", "design-a"), (stored.QueueId, stored.DesignId));

        // Bob may not use the design of another organisation; a design id that is none is refused before anything is asked.
        foreach (var (person, design) in new[] { (Bob, "design-a"), (Anna, "../x") })
        {
            var refused = await _http.SendAsync(new HttpRequestMessage(HttpMethod.Post, DeskApi.InvitesPath)
            {
                Headers = { { "Authorization", "Bearer " + Token(person) } },
                Content = JsonContent.Create(new InviteRequest(null, design), options: DeskApi.Json),
            });
            Assert.Equal((HttpStatusCode.BadRequest, "unknown_design"), (refused.StatusCode, await ErrorOf(refused)));
        }

        Assert.Single(_memory.Invites);
    }

    [Fact]
    public async Task A_person_gets_the_designs_of_their_own_queue_cleaned_and_nothing_without_a_sign_in()
    {
        async Task<HttpResponseMessage> AskAsync(string? token)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, DeskApi.DesignsPath);
            if (token is not null)
            {
                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            }

            return await _http.SendAsync(request);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await AskAsync(null)).StatusCode);
        var annas = (await (await AskAsync(Token(Anna))).Content.ReadFromJsonAsync<DeskDesignChoice[]>(DeskApi.Json))!;
        Assert.NotEmpty(annas);
        Assert.All(annas, design => Assert.True(DeskApi.IsDesignId(design.Id)));
        Assert.All(annas, design => Assert.DoesNotContain('‮', design.Name));
        Assert.Single(annas, design => design.IsDefault);
        var bobs = (await (await AskAsync(Token(Bob))).Content.ReadFromJsonAsync<DeskDesignChoice[]>(DeskApi.Json))!;
        Assert.Empty(annas.Select(design => design.Id).Intersect(bobs.Select(design => design.Id)));
    }

    [Fact]
    public async Task A_waiting_host_is_seen_and_reached_by_the_supporter_of_its_invitation_its_queue_and_who_sees_all()
    {
        var annasInvite = await ConnectAsync(new QuickRequest("ANNAS-KUNDE", "windows", "1.0", await InviteAsync(Anna)));
        var fromLink = await ConnectAsync(new QuickRequest("LINK-KUNDE", "windows", "1.0", null, Link: LinkA));
        var bobsInvite = await ConnectAsync(new QuickRequest("BOBS-KUNDE", "windows", "1.0", await InviteAsync(Bob)));
        var adHoc = await ConnectAsync(new QuickRequest("OHNE", "windows", "1.0", null));
        var desk = _app.Services.GetRequiredService<DeskService>();

        async Task<string[]> Seen(DeskPerson person) => [.. (await desk.SessionsAsync(person, CancellationToken.None)).Select(entry => entry.Name).Order()];
        async Task<bool> Reaches(DeskPerson person, string id) => (await desk.ResolveAsync(person, id, CancellationToken.None)).Target is not null;

        Assert.Equal(["ANNAS-KUNDE", "LINK-KUNDE"], await Seen(Anna));
        Assert.Equal(["ANNAS-KUNDE", "LINK-KUNDE"], await Seen(Carl));
        Assert.Equal(["BOBS-KUNDE"], await Seen(Bob));
        Assert.Empty(await Seen(Dora));
        Assert.Equal(["ANNAS-KUNDE", "BOBS-KUNDE", "LINK-KUNDE", "OHNE"], await Seen(Lead));

        // Reached: the same - and a host without an invitation or a link by anybody with its id, as before.
        foreach (var (person, expected) in new[]
        {
            (Anna, new[] { true, true, false, true }),
            (Carl, new[] { true, true, false, true }),
            (Bob, new[] { false, false, true, true }),
            (Dora, new[] { false, false, false, true }),
            (Lead, new[] { true, true, true, true }),
        })
        {
            bool[] reached = [await Reaches(person, annasInvite), await Reaches(person, fromLink), await Reaches(person, bobsInvite), await Reaches(person, adHoc)];
            Assert.Equal(expected, reached);
        }

        // A supporter of the host's queue counts as invited (no password at the PC, the question stays); the invitation's own supporter does anyway; who only sees all does not.
        async Task<bool> QueueMember(DeskPerson person, string id) => (await desk.ResolveAsync(person, id, CancellationToken.None)).Target!.QueueMember;
        Assert.True(await QueueMember(Carl, annasInvite));
        Assert.True(await QueueMember(Carl, fromLink));
        Assert.False(await QueueMember(Lead, fromLink));
        Assert.False(await QueueMember(Anna, adHoc));

        var entry = (await desk.SessionsAsync(Carl, CancellationToken.None)).Single(item => item.Name == "LINK-KUNDE");
        Assert.Equal(("design-a", LinkA, (string?)null, (string?)null), (entry.DesignId, entry.Link, entry.Invite, entry.TakenBy));

        // Over the wire: another supporter of the organisation gets a 404 for the screen of Bob's customer.
        using var screen = new ClientWebSocket();
        screen.Options.SetRequestHeader("Authorization", "Bearer " + Token(Carl));
        var refused = await Assert.ThrowsAsync<WebSocketException>(() => screen.ConnectAsync(new Uri($"ws://127.0.0.1:{_base.Port}{DeskApi.ScreenPath(bobsInvite)}"), CancellationToken.None));
        Assert.Contains("404", refused.Message + refused.InnerException?.Message);
    }

    // The designs, links and queues of a host program, in memory.
    private sealed class MemoryBranding : IDeskBranding
    {
        public Dictionary<string, DeskQuickLink> Links { get; } = [];

        public Dictionary<string, DeskBrand> Designs { get; } = [];

        public Dictionary<(string, int), byte[]> Logos { get; } = [];

        // Whose design: a person may use the designs of their own queue.
        public Dictionary<string, string> DesignQueue { get; } = [];

        public Dictionary<Guid, string> QueueOf { get; } = [];

        public HashSet<string> BlockedQueues { get; } = [];

        // Step 16 E: what the library told about the use of links (the counters of the host program).
        public List<(string Code, DeskLinkUse Use)> Used { get; } = [];

        public Task LinkUsedAsync(string code, DeskLinkUse use, CancellationToken cancellationToken)
        {
            lock (Used)
            {
                Used.Add((code, use));
            }

            return Task.CompletedTask;
        }

        public Task<DeskQuickLink?> FindLinkAsync(string code, CancellationToken cancellationToken) => Task.FromResult(Links.GetValueOrDefault(code));

        public Task<DeskBrand?> BrandAsync(string designId, CancellationToken cancellationToken) => Task.FromResult(Designs.GetValueOrDefault(designId));

        public Task<byte[]?> LogoAsync(string designId, int version, CancellationToken cancellationToken) => Task.FromResult(Logos.GetValueOrDefault((designId, version)));

        public Task<DeskInviteBranding?> InviteBrandingAsync(DeskPerson person, string? designId, CancellationToken cancellationToken)
        {
            var queue = QueueOf.GetValueOrDefault(person.Id);
            if (designId is null)
            {
                return Task.FromResult<DeskInviteBranding?>(new DeskInviteBranding(queue, DesignQueue.FirstOrDefault(pair => pair.Value == queue).Key));
            }

            return Task.FromResult(DesignQueue.GetValueOrDefault(designId) is { } owner && owner == queue ? new DeskInviteBranding(queue, designId) : null);
        }

        public Task<bool> IsQueueBlockedAsync(string queueId, CancellationToken cancellationToken) => Task.FromResult(BlockedQueues.Contains(queueId));

        public Task<IReadOnlyList<DeskDesignChoice>> DesignsForAsync(DeskPerson person, CancellationToken cancellationToken)
        {
            var queue = QueueOf.GetValueOrDefault(person.Id);
            IReadOnlyList<DeskDesignChoice> mine = [.. DesignQueue.Where(pair => pair.Value == queue).Select((pair, index) => new DeskDesignChoice(pair.Key, "Design ‮" + pair.Key, index == 0)), new DeskDesignChoice("not an id!", "Kaputt", false)];
            return Task.FromResult(mine);
        }
    }

    // People with their queues; no installed devices.
    private sealed class QueueDirectory(IReadOnlyList<DeskPerson> people) : IDeskDirectory
    {
        public Task<DeskPerson?> FindPersonAsync(Guid userId, CancellationToken cancellationToken) => Task.FromResult(people.FirstOrDefault(person => person.Id == userId));

        public Task<IReadOnlyList<DeskDeviceOffer>> OnlineDevicesAsync(DeskPerson person, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<DeskDeviceOffer>>([]);

        public Task<DeskDeviceAccess> OpenDeviceAsync(DeskPerson person, Guid deviceKey, CancellationToken cancellationToken) => Task.FromResult(new DeskDeviceAccess(DeskDeviceProblem.NotFound));
    }
}
