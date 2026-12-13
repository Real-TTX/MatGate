using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mat.Remote.Contracts.Desk;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Mat.Desk.Server.Tests;

// Step 14 A (docs/thixdesk-plan.md): the saved computers, groups and profiles of an account on the desk server (DeskComputerPaths, DeskComputerBook, IDeskStore).
public sealed partial class DeskServerTests
{
    private static readonly Guid PcA = Guid.Parse("0000000a-0000-0000-0000-000000000001");
    private static readonly Guid PcB = Guid.Parse("0000000a-0000-0000-0000-000000000002");
    private static readonly Guid GroupA = Guid.Parse("0000000b-0000-0000-0000-000000000001");
    private static readonly Guid ProfileA = Guid.Parse("0000000c-0000-0000-0000-000000000001");
    private static readonly Guid ProfileB = Guid.Parse("0000000c-0000-0000-0000-000000000002");

    private async Task<HttpResponseMessage> PutAsync(string path, string token, object body) => await _http.SendAsync(Request(HttpMethod.Put, path, token, body));

    private async Task<DeskComputerList> ListAsync(string token)
    {
        var response = await _http.SendAsync(Request(HttpMethod.Get, DeskComputerPaths.Computers, token));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<DeskComputerList>(DeskApi.Json))!;
    }

    private static async Task<(HttpStatusCode Status, string? Error)> ErrorOfAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length > 0 ? JsonNode.Parse(text)?["error"]?.GetValue<string>() : null);
    }

    private DeskComputerBook Book => _app.Services.GetRequiredService<DeskComputerBook>();

    [Fact]
    public async Task Computers_groups_and_profiles_are_saved_per_account_and_read_back_with_everything_a_later_version_wrote()
    {
        var sue = Token(MemoryDirectory.Supporter);
        Assert.Contains(DeskApi.FeatureComputers, (await _http.GetFromJsonAsync<DeskInfo>(DeskApi.InfoPath, DeskApi.Json))!.Features);
        var empty = await ListAsync(sue);
        Assert.Equal((0, 0, 0), (empty.Computers.Count, empty.Groups.Count, empty.Profiles.Count));

        var settings = new DeskConnectionSettings { Mode = DeskModes.View, Monitor = 1, Resolution = "1920x1080", Quality = "low", Usb = [new DeskUsbRule(0x0529, 0x0001, "SN1", "Dongle", Auto: true)] };
        Assert.Equal(HttpStatusCode.OK, (await PutAsync(DeskComputerPaths.Profiles + "/" + ProfileA, sue, new DeskProfile(ProfileA, "Wartung", settings, IsDefault: true))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PutAsync(DeskComputerPaths.Groups + "/" + GroupA, sue, new DeskComputerGroup(GroupA, "Kunden", 1024, ProfileA))).StatusCode);
        // The body names its fields as a later version might: an unknown field in the settings is kept.
        var body = JsonSerializer.SerializeToNode(new DeskSavedComputer(Guid.Empty, "123 456 789", "  Buchhaltung  ", GroupA, "Zweiter Stock\nlinks", ProfileA, new DeskConnectionSettings { FullScreen = true }), DeskApi.Json)!.AsObject();
        body["settings"]!["zoom"] = 125;
        var put = await PutAsync(DeskComputerPaths.Computers + "/" + PcA, sue, body);
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var saved = (await put.Content.ReadFromJsonAsync<DeskSavedComputer>(DeskApi.Json))!;
        Assert.Equal((PcA, "123456789", "Buchhaltung", "Zweiter Stock\nlinks"), (saved.Id, saved.DeskId, saved.Name, saved.Note));
        Assert.NotNull(saved.Updated);

        var list = await ListAsync(sue);
        var computer = Assert.Single(list.Computers);
        Assert.Equal((GroupA, ProfileA, true), (computer.GroupId, computer.ProfileId, computer.Settings!.FullScreen));
        Assert.Equal(125, computer.Settings.Extra!["zoom"].GetInt32());
        Assert.Equal("Kunden", Assert.Single(list.Groups).Name);
        var profile = Assert.Single(list.Profiles);
        Assert.Equal(("Wartung", true, "1920x1080", "SN1"), (profile.Name, profile.IsDefault, profile.Settings.Resolution, profile.Settings.Usb![0].Serial));
        // What counts for the computer: its own over its profile.
        Assert.Equal((DeskModes.View, 1, true), (list.Effective(computer).Mode, list.Effective(computer).Monitor, list.Effective(computer).FullScreen));

        // Kept in the host program's store under the person's id - and nobody else sees it.
        Assert.True(_memory.Computers.ContainsKey(MemoryDirectory.Supporter.Id.ToString("D")));
        var pat = Token(MemoryDirectory.Pat);
        Assert.Empty((await ListAsync(pat)).Computers);
        Assert.Equal((HttpStatusCode.NotFound, "unknown_computer"), await ErrorOfAsync(await _http.SendAsync(Request(HttpMethod.Delete, DeskComputerPaths.Computers + "/" + PcA, pat))));
        Assert.Equal((HttpStatusCode.NotFound, "unknown_group"), await ErrorOfAsync(await PutAsync(DeskComputerPaths.Computers + "/" + PcB, pat, new DeskSavedComputer(PcB, "111111111", "X", GroupA))));

        // Replaced by its id, then deleted.
        Assert.Equal(HttpStatusCode.OK, (await PutAsync(DeskComputerPaths.Computers + "/" + PcA, sue, saved with { Name = "Empfang", Note = "" })).StatusCode);
        Assert.Equal(("Empfang", (string?)null), (Assert.Single((await ListAsync(sue)).Computers).Name, (await ListAsync(sue)).Computers[0].Note));
        Assert.Equal(HttpStatusCode.NoContent, (await _http.SendAsync(Request(HttpMethod.Delete, DeskComputerPaths.Computers + "/" + PcA, sue))).StatusCode);
        Assert.Empty((await ListAsync(sue)).Computers);
    }

    [Fact]
    public async Task What_does_not_pass_the_checks_is_refused_with_its_reason()
    {
        var sue = Token(MemoryDirectory.Supporter);
        var path = DeskComputerPaths.Computers + "/" + PcA;

        Assert.Equal((HttpStatusCode.BadRequest, "bad_request"), await ErrorOfAsync(await PutAsync(path, sue, new DeskSavedComputer(PcA, "12345678", "PC"))));
        Assert.Equal((HttpStatusCode.BadRequest, "bad_request"), await ErrorOfAsync(await PutAsync(path, sue, new DeskSavedComputer(PcA, "12345678a", "PC"))));
        Assert.Equal((HttpStatusCode.BadRequest, "bad_request"), await ErrorOfAsync(await PutAsync(path, sue, new DeskSavedComputer(PcA, "123456789", "   "))));
        Assert.Equal((HttpStatusCode.BadRequest, "bad_request"), await ErrorOfAsync(await PutAsync(DeskComputerPaths.Computers + "/not-a-guid", sue, new DeskSavedComputer(PcA, "123456789", "PC"))));
        Assert.Equal((HttpStatusCode.BadRequest, "too_long"), await ErrorOfAsync(await PutAsync(path, sue, new DeskSavedComputer(PcA, "123456789", new string('x', DeskComputerLimits.MaxName + 1)))));
        Assert.Equal((HttpStatusCode.BadRequest, "too_long"), await ErrorOfAsync(await PutAsync(path, sue, new DeskSavedComputer(PcA, "123456789", "PC", Note: new string('x', DeskComputerLimits.MaxNote + 1)))));
        Assert.Equal((HttpStatusCode.BadRequest, "bad_settings"), await ErrorOfAsync(await PutAsync(path, sue, new DeskSavedComputer(PcA, "123456789", "PC", Settings: new DeskConnectionSettings { Quality = "ultra" }))));
        Assert.Equal((HttpStatusCode.BadRequest, "bad_settings"), await ErrorOfAsync(await PutAsync(path, sue, new DeskSavedComputer(PcA, "123456789", "PC", Settings: new DeskConnectionSettings { Resolution = "10x10" }))));
        Assert.Equal((HttpStatusCode.BadRequest, "bad_settings"), await ErrorOfAsync(await PutAsync(DeskComputerPaths.Profiles + "/" + ProfileA, sue, new DeskProfile(ProfileA, "P", new DeskConnectionSettings { Mode = "steer" }))));
        Assert.Equal((HttpStatusCode.NotFound, "unknown_group"), await ErrorOfAsync(await PutAsync(path, sue, new DeskSavedComputer(PcA, "123456789", "PC", GroupId: GroupA))));
        Assert.Equal((HttpStatusCode.NotFound, "unknown_profile"), await ErrorOfAsync(await PutAsync(path, sue, new DeskSavedComputer(PcA, "123456789", "PC", ProfileId: ProfileA))));
        Assert.Equal((HttpStatusCode.NotFound, "unknown_profile"), await ErrorOfAsync(await PutAsync(DeskComputerPaths.Groups + "/" + GroupA, sue, new DeskComputerGroup(GroupA, "G", ProfileId: ProfileA))));
        Assert.Equal((HttpStatusCode.NotFound, "unknown_group"), await ErrorOfAsync(await _http.SendAsync(Request(HttpMethod.Delete, DeskComputerPaths.Groups + "/" + GroupA, sue))));
        Assert.Equal((HttpStatusCode.NotFound, "unknown_profile"), await ErrorOfAsync(await _http.SendAsync(Request(HttpMethod.Delete, DeskComputerPaths.Profiles + "/" + ProfileA, sue))));
        Assert.Empty(_memory.Computers.Values.SelectMany(list => list.Computers));

        // Without a token, with a wrong one: 401 (an app signs in again); with the token of another app: 403.
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.SendAsync(Request(HttpMethod.Get, DeskComputerPaths.Computers))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.SendAsync(Request(HttpMethod.Get, DeskComputerPaths.Computers, "mgd_wrong"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.SendAsync(Request(HttpMethod.Get, DeskComputerPaths.Computers, Token(MemoryDirectory.Gone)))).StatusCode);
        Assert.Equal((HttpStatusCode.Forbidden, "forbidden"), await ErrorOfAsync(await _http.SendAsync(Request(HttpMethod.Get, DeskComputerPaths.Computers, Token(MemoryDirectory.Supporter, app: "thixgate")))));
    }

    [Fact]
    public async Task Only_one_profile_is_the_default_and_deleting_a_group_or_a_profile_lets_go_of_it_where_it_was_used()
    {
        var sue = Token(MemoryDirectory.Supporter);
        await PutAsync(DeskComputerPaths.Profiles + "/" + ProfileA, sue, new DeskProfile(ProfileA, "A", DeskConnectionSettings.Empty, IsDefault: true));
        await PutAsync(DeskComputerPaths.Profiles + "/" + ProfileB, sue, new DeskProfile(ProfileB, "B", new DeskConnectionSettings { Quality = "low" }, IsDefault: true));
        var profiles = (await ListAsync(sue)).Profiles;
        Assert.Equal([("A", false), ("B", true)], profiles.Select(profile => (profile.Name, profile.IsDefault)).ToArray());

        await PutAsync(DeskComputerPaths.Groups + "/" + GroupA, sue, new DeskComputerGroup(GroupA, "Kunden", ProfileId: ProfileA));
        await PutAsync(DeskComputerPaths.Computers + "/" + PcA, sue, new DeskSavedComputer(PcA, "123456789", "PC A", GroupA, ProfileId: ProfileA));
        await PutAsync(DeskComputerPaths.Computers + "/" + PcB, sue, new DeskSavedComputer(PcB, "987654321", "PC B", GroupA));

        Assert.Equal(HttpStatusCode.NoContent, (await _http.SendAsync(Request(HttpMethod.Delete, DeskComputerPaths.Profiles + "/" + ProfileA, sue))).StatusCode);
        var list = await ListAsync(sue);
        Assert.Null(list.Groups.Single().ProfileId);
        Assert.All(list.Computers, computer => Assert.Null(computer.ProfileId));
        // The default (B) counts for them now.
        Assert.Equal("low", list.Effective(list.Computers[0]).Quality);

        Assert.Equal(HttpStatusCode.NoContent, (await _http.SendAsync(Request(HttpMethod.Delete, DeskComputerPaths.Groups + "/" + GroupA, sue))).StatusCode);
        list = await ListAsync(sue);
        Assert.Empty(list.Groups);
        Assert.Equal(2, list.Computers.Count);
        Assert.All(list.Computers, computer => Assert.Null(computer.GroupId));
    }

    [Fact]
    public async Task The_limits_of_an_account_hold_and_a_replacement_does_not_count_twice()
    {
        var person = MemoryDirectory.Supporter;
        var book = Book;
        for (var count = 0; count < DeskComputerLimits.MaxProfiles; count++)
        {
            Assert.True(book.PutProfile(person, Guid.NewGuid(), new DeskProfile(Guid.Empty, "P" + count, DeskConnectionSettings.Empty)).Ok);
        }

        Assert.Equal(DeskComputerBook.Problem.TooMany, book.PutProfile(person, Guid.NewGuid(), new DeskProfile(Guid.Empty, "one more", DeskConnectionSettings.Empty)).Problem);
        for (var count = 0; count < DeskComputerLimits.MaxGroups; count++)
        {
            Assert.True(book.PutGroup(person, Guid.NewGuid(), new DeskComputerGroup(Guid.Empty, "G" + count)).Ok);
        }

        Assert.Equal(DeskComputerBook.Problem.TooMany, book.PutGroup(person, Guid.NewGuid(), new DeskComputerGroup(Guid.Empty, "one more")).Problem);
        var ids = Enumerable.Range(0, DeskComputerLimits.MaxComputers).Select(_ => Guid.NewGuid()).ToList();
        foreach (var id in ids)
        {
            Assert.True(book.PutComputer(person, id, new DeskSavedComputer(id, "123456789", "PC")).Ok);
        }

        var sue = Token(person);
        Assert.Equal((HttpStatusCode.Conflict, "too_many"), await ErrorOfAsync(await PutAsync(DeskComputerPaths.Computers + "/" + Guid.NewGuid(), sue, new DeskSavedComputer(Guid.Empty, "123456789", "one more"))));
        // A computer that is there may be changed.
        Assert.Equal(HttpStatusCode.OK, (await PutAsync(DeskComputerPaths.Computers + "/" + ids[0], sue, new DeskSavedComputer(ids[0], "123456789", "renamed"))).StatusCode);
        // Another account has its own limits.
        Assert.True(book.PutComputer(MemoryDirectory.Pat, Guid.NewGuid(), new DeskSavedComputer(Guid.Empty, "123456789", "PC")).Ok);
    }

    [Fact]
    public async Task The_import_of_the_app_keeps_what_is_there_matches_groups_by_name_and_leaves_out_what_does_not_pass()
    {
        var sue = Token(MemoryDirectory.Supporter);
        await PutAsync(DeskComputerPaths.Groups + "/" + GroupA, sue, new DeskComputerGroup(GroupA, "Kunden"));
        await PutAsync(DeskComputerPaths.Computers + "/" + PcA, sue, new DeskSavedComputer(PcA, "123456789", "Schon da", Note: "bleibt"));

        var theirKunden = Guid.NewGuid();
        var theirBuero = Guid.NewGuid();
        var import = new DeskComputerImport(
            [
                new DeskSavedComputer(Guid.NewGuid(), "123 456 789", "Aus der App", theirKunden, "überschreibt nicht"),
                new DeskSavedComputer(Guid.NewGuid(), "111222333", "Kasse", theirKunden, Settings: new DeskConnectionSettings { Monitor = 1 }),
                new DeskSavedComputer(Guid.NewGuid(), "444555666", "Chef", theirBuero, ProfileId: Guid.NewGuid()),
                new DeskSavedComputer(Guid.NewGuid(), "777888999", "Ohne Gruppe", Guid.NewGuid()),
                new DeskSavedComputer(Guid.NewGuid(), "12", "kaputt"),
                new DeskSavedComputer(Guid.NewGuid(), "555555555", "falsche Einstellung", Settings: new DeskConnectionSettings { Picture = "gif" }),
            ],
            [new DeskComputerGroup(theirKunden, "kunden"), new DeskComputerGroup(theirBuero, "Büro", 2048)]);
        var response = await _http.SendAsync(Request(HttpMethod.Post, DeskComputerPaths.Import, sue, import));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var list = (await response.Content.ReadFromJsonAsync<DeskComputerList>(DeskApi.Json))!;

        Assert.Equal(["Chef", "Kasse", "Ohne Gruppe", "Schon da"], list.Computers.Select(computer => computer.Name).ToArray());
        Assert.Equal("bleibt", list.Computers.Single(computer => computer.DeskId == "123456789").Note);
        Assert.Equal(GroupA, list.Computers.Single(computer => computer.Name == "Kasse").GroupId);
        var buero = list.Groups.Single(group => group.Name == "Büro");
        Assert.Equal(2, list.Groups.Count);
        Assert.Equal(buero.Id, list.Computers.Single(computer => computer.Name == "Chef").GroupId);
        Assert.Null(list.Computers.Single(computer => computer.Name == "Chef").ProfileId);
        Assert.Null(list.Computers.Single(computer => computer.Name == "Ohne Gruppe").GroupId);
        Assert.Equal(1, list.Computers.Single(computer => computer.Name == "Kasse").Settings!.Monitor);

        // A second import of the same changes nothing.
        var again = (await (await _http.SendAsync(Request(HttpMethod.Post, DeskComputerPaths.Import, sue, import))).Content.ReadFromJsonAsync<DeskComputerList>(DeskApi.Json))!;
        Assert.Equal((4, 2), (again.Computers.Count, again.Groups.Count));
        Assert.Equal((HttpStatusCode.BadRequest, "bad_request"), await ErrorOfAsync(await _http.SendAsync(Request(HttpMethod.Post, DeskComputerPaths.Import, sue))));
    }

    [Fact]
    public async Task A_store_that_keeps_no_computers_does_not_list_the_feature_and_answers_501()
    {
        _memory.KeepsComputers = false;
        Assert.DoesNotContain(DeskApi.FeatureComputers, (await _http.GetFromJsonAsync<DeskInfo>(DeskApi.InfoPath, DeskApi.Json))!.Features);
        var sue = Token(MemoryDirectory.Supporter);
        Assert.Equal((HttpStatusCode.NotImplemented, "not_supported"), await ErrorOfAsync(await _http.SendAsync(Request(HttpMethod.Get, DeskComputerPaths.Computers, sue))));
        Assert.Equal((HttpStatusCode.NotImplemented, "not_supported"), await ErrorOfAsync(await PutAsync(DeskComputerPaths.Computers + "/" + PcA, sue, new DeskSavedComputer(PcA, "123456789", "PC"))));
    }

    [Fact]
    public async Task The_host_programs_browser_session_counts_but_a_change_only_from_a_page_of_this_server()
    {
        var options = _app.Services.GetRequiredService<DeskServerOptions>();
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.SendAsync(Request(HttpMethod.Get, DeskComputerPaths.Computers))).StatusCode);
        // The host program's sign-in, played by a header.
        options.BrowserPerson = context => Task.FromResult(context.Request.Headers["X-Test-Person"] == "sue" ? MemoryDirectory.Supporter : context.Request.Headers["X-Test-Person"] == "gone" ? MemoryDirectory.Gone : null);

        HttpRequestMessage Browser(HttpMethod method, string path, object? body = null, string? origin = null, string person = "sue")
        {
            var request = Request(method, path, null, body);
            request.Headers.Add("X-Test-Person", person);
            if (origin is not null)
            {
                request.Headers.Add("Origin", origin);
            }

            return request;
        }

        var computer = new DeskSavedComputer(PcA, "123456789", "Vom Browser");
        Assert.Equal((HttpStatusCode.Forbidden, "forbidden"), await ErrorOfAsync(await _http.SendAsync(Browser(HttpMethod.Put, DeskComputerPaths.Computers + "/" + PcA, computer))));
        Assert.Equal((HttpStatusCode.Forbidden, "forbidden"), await ErrorOfAsync(await _http.SendAsync(Browser(HttpMethod.Put, DeskComputerPaths.Computers + "/" + PcA, computer, "https://evil.example.com"))));
        Assert.Equal(HttpStatusCode.OK, (await _http.SendAsync(Browser(HttpMethod.Put, DeskComputerPaths.Computers + "/" + PcA, computer, $"http://127.0.0.1:{_base.Port}"))).StatusCode);
        var read = await _http.SendAsync(Browser(HttpMethod.Get, DeskComputerPaths.Computers));
        Assert.Equal("Vom Browser", Assert.Single((await read.Content.ReadFromJsonAsync<DeskComputerList>(DeskApi.Json))!.Computers).Name);
        // The same list as the app's.
        Assert.Equal("Vom Browser", Assert.Single((await ListAsync(Token(MemoryDirectory.Supporter))).Computers).Name);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.SendAsync(Browser(HttpMethod.Get, DeskComputerPaths.Computers, person: "gone"))).StatusCode);
    }

    [Fact]
    public async Task Fields_of_a_later_version_are_kept_only_within_their_limits_and_bodies_only_up_to_theirs()
    {
        var sue = Token(MemoryDirectory.Supporter);
        var path = DeskComputerPaths.Computers + "/" + PcA;
        JsonObject Body(int fields, int length)
        {
            var body = JsonSerializer.SerializeToNode(new DeskSavedComputer(PcA, "123456789", "PC", Settings: new DeskConnectionSettings { FullScreen = true }), DeskApi.Json)!.AsObject();
            for (var index = 0; index < fields; index++)
            {
                body["settings"]![$"later{index}"] = new string('x', length);
            }

            return body;
        }

        Assert.Equal(HttpStatusCode.OK, (await PutAsync(path, sue, Body(DeskComputerLimits.MaxExtraFields, 10))).StatusCode);
        Assert.Equal((HttpStatusCode.BadRequest, "bad_settings"), await ErrorOfAsync(await PutAsync(path, sue, Body(DeskComputerLimits.MaxExtraFields + 1, 1))));
        Assert.Equal((HttpStatusCode.BadRequest, "bad_settings"), await ErrorOfAsync(await PutAsync(path, sue, Body(1, DeskComputerLimits.MaxExtraBytes))));
        Assert.Equal("extra", new DeskConnectionSettings { Extra = new() { ["a"] = JsonSerializer.SerializeToElement(new string('y', 5000)) } }.Problem());
        Assert.Equal(DeskComputerLimits.MaxExtraFields, Assert.Single((await ListAsync(sue)).Computers).Settings!.Extra!.Count);

        // A body over 64 KB (a note far too long would be refused anyway, but it is not even read), an import over 2 MB: 413.
        var huge = await PutAsync(path, sue, new DeskSavedComputer(PcA, "123456789", "PC", Note: new string('n', DeskComputerLimits.MaxBodyBytes)));
        Assert.Equal((HttpStatusCode.RequestEntityTooLarge, "too_large"), await ErrorOfAsync(huge));
        var group = await PutAsync(DeskComputerPaths.Groups + "/" + GroupA, sue, new DeskComputerGroup(GroupA, new string('g', DeskComputerLimits.MaxBodyBytes)));
        Assert.Equal((HttpStatusCode.RequestEntityTooLarge, "too_large"), await ErrorOfAsync(group));
        var many = Enumerable.Range(0, 30_000).Select(index => new DeskSavedComputer(Guid.NewGuid(), "123456789", "PC " + index, Note: "Notiz")).ToList();
        var import = await _http.SendAsync(Request(HttpMethod.Post, DeskComputerPaths.Import, sue, new DeskComputerImport(many, [])));
        Assert.Equal((HttpStatusCode.RequestEntityTooLarge, "too_large"), await ErrorOfAsync(import));
        // Within the limit the import is read as before.
        var some = await _http.SendAsync(Request(HttpMethod.Post, DeskComputerPaths.Import, sue, new DeskComputerImport([.. many.Take(3)], [])));
        Assert.Equal(HttpStatusCode.OK, some.StatusCode);
    }
}
