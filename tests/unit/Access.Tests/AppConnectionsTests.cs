using System.Text.Json.Nodes;
using Matgate.Models;
using Matgate.Services;
using Xunit;

namespace Matgate.Access.Tests;

// Connections written back by an app (/app/api/connections), over HTTP with a device token: who may, what a change moves and what it leaves, and that a
// password or key goes in and never comes out again - not in an answer, not in an error, not in the log.
public sealed class AppConnectionsTests : IAsyncLifetime
{
    private const string Secret = " geheim-456 ";
    private const string KeyBody = "c2NobHVlc3NlbC1kZXMtdGVzdHM";
    private const string Key = "-----BEGIN OPENSSH PRIVATE KEY-----\r\n" + KeyBody + "\r\n-----END OPENSSH PRIVATE KEY-----\r\n";
    private const string CleanKey = "-----BEGIN OPENSSH PRIVATE KEY-----\n" + KeyBody + "\n-----END OPENSSH PRIVATE KEY-----";

    private readonly MatgateUser _anna = new() { UserName = "anna" };
    private readonly MatgateUser _bernd = new() { UserName = "bernd", CanCreateServers = true };
    private readonly MatgateUser _chef = new() { UserName = "chef", CanManageServers = true };
    private readonly Credential _credential = new() { Name = "Lab-Admin", UserName = "labadmin", Password = "aus-dem-speicher", Domain = "LAB", PrivateKey = "" };
    private readonly ServerEndpoint _ssh = new() { Name = "Shell", Protocol = ServerProtocol.Ssh, Host = "shell", Port = 22, UserName = "root", Password = "altes-passwort", FolderName = "Lab", Notes = "Notiz" };
    private readonly ServerEndpoint _rdp = new() { Name = "PC", Protocol = ServerProtocol.Rdp, Host = "pc", Port = 3389, UserName = "u", FolderName = "Lab" };
    private readonly ServerEndpoint _shared;
    private AppFilesHost _host = null!;
    private string _token = "";

    public AppConnectionsTests() =>
        _shared = new() { Name = "Mit Zugangsdaten", Protocol = ServerProtocol.Ssh, Host = "cred", Port = 22, CredentialId = _credential.Id };

    public async Task InitializeAsync()
    {
        _host = await AppFilesHost.StartAsync(new FolderGateway(Path.GetTempPath()));
        await _host.Store.UpdateUsersAsync(users => users.AddRange([_anna, _bernd, _chef]));
        await _host.Store.UpdateCredentialsAsync(credentials => credentials.Add(_credential));
        await _host.Store.UpdateServersAsync(servers => servers.AddRange([_ssh, _rdp, _shared]));
        foreach (var server in new[] { _ssh, _rdp, _shared })
        {
            await GrantAsync(server.Id, AccessLevel.Edit);
        }

        _token = _host.Token(_anna);
    }

    public async Task DisposeAsync() => await _host.DisposeAsync();

    private Task GrantAsync(Guid server, AccessLevel level) => _host.Store.UpdateGrantsAsync(grants =>
    {
        grants.RemoveAll(grant => grant.TargetId == server);
        grants.Add(new AccessGrant { TargetKind = AccessTargetKind.Server, TargetId = server, PrincipalKind = AccessPrincipalKind.User, PrincipalId = _anna.Id, Level = level });
    });

    private async Task<(int Status, JsonNode? Body, string Text)> SendAsync(HttpMethod method, string path, object? body = null, string? token = null)
    {
        using var request = AppFilesHost.Request(method, path, token ?? _token, body: body);
        using var response = await _host.Http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return ((int)response.StatusCode, text.StartsWith('{') ? JsonNode.Parse(text) : null, text);
    }

    private Task<(int Status, JsonNode? Body, string Text)> PutAsync(Guid id, object body, string? token = null) =>
        SendAsync(HttpMethod.Put, "/app/api/connections/" + id, body, token);

    private Task<(int Status, JsonNode? Body, string Text)> PostAsync(object body, string? token = null) =>
        SendAsync(HttpMethod.Post, "/app/api/connections", body, token);

    private async Task<ServerEndpoint> StoredAsync(Guid id) => (await _host.Store.FindServerByIdAsync(id))!;

    private async Task<JsonNode> InLibraryAsync(Guid id, string? token = null) =>
        (await SendAsync(HttpMethod.Get, "/app/api/library", token: token)).Body!["connections"]!.AsArray().Single(item => item!["id"]!.GetValue<Guid>() == id)!;

    private static void Refused((int Status, JsonNode? Body, string Text) answer, int status, string error, string? field)
    {
        Assert.Equal((status, error, field), (answer.Status, answer.Body?["error"]?.GetValue<string>(), answer.Body?["field"]?.GetValue<string>()));
        Assert.Equal(["error", "field"], answer.Body!.AsObject().Select(entry => entry.Key).ToArray());
    }

    private static (bool Password, bool Key, bool Login, string Credential) Login(JsonNode item) =>
        (item["hasPassword"]!.GetValue<bool>(), item["hasPrivateKey"]!.GetValue<bool>(), item["hasStoredLogin"]!.GetValue<bool>(), item["credentialName"]!.GetValue<string>());

    [Fact]
    public async Task An_app_learns_that_a_login_can_be_stored()
    {
        var me = await SendAsync(HttpMethod.Get, "/app/api/me");
        Assert.Contains("connectionLogin", me.Body!["features"]!.AsArray().Select(feature => feature!.GetValue<string>()));
    }

    [Fact]
    public async Task A_password_is_set_as_typed_kept_when_not_named_and_removed_when_empty()
    {
        var answer = await PutAsync(_ssh.Id, new { password = Secret });
        Assert.Equal(200, answer.Status);
        Assert.Equal((true, false, true, ""), Login(answer.Body!));
        Assert.Equal(Secret, (await StoredAsync(_ssh.Id)).Password);

        foreach (var body in new object[] { new { name = "Shell 2" }, new { notes = "x", password = (string?)null, privateKey = (string?)null } })
        {
            Assert.Equal(200, (await PutAsync(_ssh.Id, body)).Status);
            Assert.Equal(Secret, (await StoredAsync(_ssh.Id)).Password);
        }

        answer = await PutAsync(_ssh.Id, new { password = "" });
        Assert.Equal((false, false, false, ""), Login(answer.Body!));
        Assert.Equal("", (await StoredAsync(_ssh.Id)).Password);
        Assert.False((await InLibraryAsync(_ssh.Id))["hasPassword"]!.GetValue<bool>());
    }

    [Fact]
    public async Task A_key_is_set_cleaned_kept_and_removed_beside_the_password()
    {
        var answer = await PutAsync(_ssh.Id, new { privateKey = Key });
        Assert.Equal((true, true, true, ""), Login(answer.Body!));
        Assert.Equal((CleanKey, "altes-passwort"), ((await StoredAsync(_ssh.Id)).PrivateKey, (await StoredAsync(_ssh.Id)).Password));

        await PutAsync(_ssh.Id, new { password = "" });
        Assert.Equal((false, true, true, ""), Login(await InLibraryAsync(_ssh.Id)));

        await PutAsync(_ssh.Id, new { privateKey = "" });
        Assert.Equal((false, false, false, ""), Login(await InLibraryAsync(_ssh.Id)));
        Assert.Equal("", (await StoredAsync(_ssh.Id)).PrivateKey);
    }

    [Fact]
    public async Task A_login_that_is_not_right_is_refused_at_its_field_and_nothing_changes()
    {
        Refused(await PutAsync(_ssh.Id, new { name = "Neu", password = new string('x', 1025) }), 400, "too_long", "password");
        Refused(await PutAsync(_ssh.Id, new { name = "Neu", privateKey = "kein-schluessel" }), 400, "invalid", "privateKey");
        Refused(await PutAsync(_ssh.Id, new { name = "Neu", privateKey = "   " }), 400, "invalid", "privateKey");
        Refused(await PutAsync(_ssh.Id, new { name = "Neu", privateKey = CleanKey + new string('A', 32 * 1024) }), 400, "invalid", "privateKey");
        Refused(await PutAsync(_rdp.Id, new { name = "Neu", privateKey = Key }), 400, "invalid", "privateKey");
        Refused(await PutAsync(_ssh.Id, new { name = "Neu", password = 5 }), 400, "invalid_request", null);
        Refused(await PostAsync(new { name = "Neu", protocol = "rdp", host = "h", privateKey = Key }, _host.Token(_bernd)), 400, "invalid", "privateKey");
        Refused(await PutAsync(_rdp.Id, new { domain = new string('x', 201) }), 400, "too_long", "domain");

        Assert.Equal(("Shell", "altes-passwort", "", "PC"), ((await StoredAsync(_ssh.Id)).Name, (await StoredAsync(_ssh.Id)).Password, (await StoredAsync(_ssh.Id)).PrivateKey, (await StoredAsync(_rdp.Id)).Name));
        Assert.Equal(200, (await PutAsync(_ssh.Id, new { password = new string('x', 1024) })).Status);
    }

    [Fact]
    public async Task Stored_credentials_stay_what_they_are_and_nothing_of_them_is_written_into_the_connection()
    {
        foreach (var value in new[] { "neu", "" })
        {
            Refused(await PutAsync(_shared.Id, new { name = "x", password = value }), 400, "credential", "password");
            Refused(await PutAsync(_shared.Id, new { name = "x", privateKey = value }), 400, "credential", "privateKey");
        }

        // The answer to a change is the item as the library has it: the user, and that there is a login, from the credentials.
        var answer = await PutAsync(_shared.Id, new { name = "Umbenannt", userName = "jemand", domain = "ELSE", folder = "Lab" });
        Assert.Equal(200, answer.Status);
        Assert.Equal((false, false, true, "Lab-Admin"), Login(answer.Body!));
        Assert.Equal(("Umbenannt", "labadmin"), (answer.Body!["name"]!.GetValue<string>(), answer.Body!["userName"]!.GetValue<string>()));
        Assert.Equal((await InLibraryAsync(_shared.Id)).ToJsonString(), answer.Body!.ToJsonString());

        // On the disk: the reference alone.
        var stored = JsonNode.Parse(_host.Stored("servers.json"))!.AsArray().Single(server => Text(server!, "Id") == _shared.Id.ToString())!;
        Assert.Equal(("", "", "", "", _credential.Id.ToString()), (Text(stored, "UserName"), Text(stored, "Password"), Text(stored, "Domain"), Text(stored, "PrivateKey"), Text(stored, "CredentialId")));
        Assert.DoesNotContain("labadmin", _host.Stored("servers.json"));
        Assert.Equal("aus-dem-speicher", (await _host.Store.GetCredentialsAsync()).Single().Password);
    }

    private static string Text(JsonNode node, string name) =>
        node.AsObject().Single(entry => string.Equals(entry.Key, name, StringComparison.OrdinalIgnoreCase)).Value?.GetValue<string>() ?? "";

    [Fact]
    public async Task A_password_and_a_key_are_encrypted_on_the_disk_and_appear_in_no_answer_error_or_log()
    {
        var bernd = _host.Token(_bernd);
        var created = await PostAsync(new { name = "Neu", protocol = "ssh", host = "neu", userName = "root", password = Secret, privateKey = Key }, bernd);
        var id = created.Body!["id"]!.GetValue<Guid>();
        string[] answers =
        [
            created.Text,
            (await PutAsync(_ssh.Id, new { password = Secret, privateKey = Key })).Text,
            (await PutAsync(_shared.Id, new { password = Secret })).Text,
            (await PutAsync(_shared.Id, new { privateKey = Key })).Text,
            (await PutAsync(_rdp.Id, new { password = Secret, privateKey = Key })).Text,
            (await PutAsync(_ssh.Id, new { password = Secret, port = "x" })).Text,
            (await PutAsync(_ssh.Id, new { password = Secret + new string('x', 1024) })).Text,
            (await SendAsync(HttpMethod.Get, "/app/api/library")).Text,
            (await SendAsync(HttpMethod.Get, "/app/api/library", token: bernd)).Text,
        ];

        Assert.Equal((Secret, CleanKey), ((await StoredAsync(id)).Password, (await StoredAsync(id)).PrivateKey));
        Assert.Contains(_host.Log.Lines, line => line.Contains("created connection"));
        Assert.Contains(_host.Log.Lines, line => line.Contains("changed connection"));
        foreach (var text in answers.Concat(_host.Log.Lines).Append(_host.Stored("servers.json")).Append(_host.Stored("credentials.json")))
        {
            Assert.DoesNotContain(Secret.Trim(), text);
            Assert.DoesNotContain(KeyBody, text);
            Assert.DoesNotContain("aus-dem-speicher", text);
        }

        Assert.DoesNotContain("geheim", new AppLibrary.ConnectionChange("n", null, null, null, null, null, null, null, null, null, null, Password: "geheim").ToString());
    }

    [Fact]
    public async Task A_new_connection_is_private_or_shared_as_the_user_may_and_has_its_login()
    {
        Refused(await PostAsync(new { name = "Neu", protocol = "vnc", host = "h", password = Secret }), 403, "forbidden", null);

        var bernd = _host.Token(_bernd);
        var own = await PostAsync(new { name = "Neu", protocol = "vnc", host = "h", password = Secret, folder = "Lab/Neu" }, bernd);
        Assert.Equal(201, own.Status);
        Assert.Equal((true, false, true, ""), Login(own.Body!));
        Assert.Equal((true, "Lab/Neu", 5900, "Manage"), (own.Body!["isPrivate"]!.GetValue<bool>(), own.Body!["folder"]!.GetValue<string>(), own.Body!["port"]!.GetValue<int>(), own.Body!["level"]!.GetValue<string>()));
        Assert.Equal((await InLibraryAsync(own.Body!["id"]!.GetValue<Guid>(), bernd)).ToJsonString(), own.Body!.ToJsonString());
        Refused(await PostAsync(new { name = "Neu", protocol = "vnc", host = "h", shared = true }, bernd), 403, "forbidden", null);

        var shared = await PostAsync(new { name = "Neu", protocol = "vnc", host = "h" }, _host.Token(_chef));
        Assert.Equal((201, false), (shared.Status, shared.Body!["isPrivate"]!.GetValue<bool>()));
        Assert.Equal((false, false, false, ""), Login(shared.Body!));
    }

    [Fact]
    public async Task Edit_moves_a_shared_connection_and_leaves_owner_rights_credentials_and_tunnel()
    {
        await _host.Store.UpdateServersAsync(servers => servers.Single(server => server.Id == _ssh.Id).TunnelId = _rdp.Id);
        var grants = _host.Stored("grants.json");
        var answer = await PutAsync(_ssh.Id, new
        {
            folder = " Büro / Neu ", shared = false, ownerUserId = _anna.Id, isPrivate = true, credentialId = _credential.Id, tunnelId = Guid.NewGuid(), level = "Manage", isEnabled = false,
        });

        Assert.Equal((200, "Büro/Neu", false, "Edit", false), (answer.Status, answer.Body!["folder"]!.GetValue<string>(), answer.Body!["isPrivate"]!.GetValue<bool>(), answer.Body!["level"]!.GetValue<string>(), answer.Body!["canDelete"]!.GetValue<bool>()));
        var stored = await StoredAsync(_ssh.Id);
        Assert.Equal(((Guid?)null, (Guid?)null, (Guid?)_rdp.Id, true), (stored.OwnerUserId, stored.CredentialId, stored.TunnelId, stored.IsEnabled));
        Assert.Equal(("Shell", "shell", 22, "root", "altes-passwort", "Notiz"), (stored.Name, stored.Host, stored.Port, stored.UserName, stored.Password, stored.Notes));
        Assert.Equal(grants, _host.Stored("grants.json"));
    }

    [Fact]
    public async Task A_right_that_came_from_the_old_folder_ends_with_the_move_and_the_answer_says_so()
    {
        await _host.Store.UpdateGrantsAsync(grants => grants.RemoveAll(grant => grant.TargetId == _ssh.Id));
        var folders = await _host.Store.EnsureSharedFoldersAsync(["Lab"]);
        await _host.Store.UpdateGrantsAsync(grants => grants.Add(new AccessGrant
        {
            TargetKind = AccessTargetKind.Folder, TargetId = folders.Values.Single().Id, PrincipalKind = AccessPrincipalKind.User, PrincipalId = _anna.Id, Level = AccessLevel.Edit,
        }));

        var answer = await PutAsync(_ssh.Id, new { folder = "Woanders" });
        Assert.Equal((200, "None"), (answer.Status, answer.Body!["level"]!.GetValue<string>()));
        Refused(await PutAsync(_ssh.Id, new { folder = "Lab" }), 404, "not_found", null);
    }

    [Fact]
    public async Task Changing_a_login_takes_edit_and_somebody_who_may_nothing_learns_nothing()
    {
        await GrantAsync(_ssh.Id, AccessLevel.Connect);
        Refused(await PutAsync(_ssh.Id, new { password = Secret }), 403, "forbidden", null);
        Refused(await PutAsync(_ssh.Id, new { password = Secret }, _host.Token(_bernd)), 404, "not_found", null);
        Assert.Equal(401, (await PutAsync(_ssh.Id, new { password = Secret }, "mgd_wrong")).Status);
        Assert.Equal("altes-passwort", (await StoredAsync(_ssh.Id)).Password);
    }

    [Fact]
    public async Task Deleting_takes_manage_or_a_server_manager_but_never_somebody_elses_registered_device()
    {
        Refused(await SendAsync(HttpMethod.Delete, "/app/api/connections/" + _ssh.Id), 403, "forbidden", null);
        Assert.Equal(204, (await SendAsync(HttpMethod.Delete, "/app/api/connections/" + _ssh.Id, token: _host.Token(_chef))).Status);
        Assert.Null(await _host.Store.FindServerByIdAsync(_ssh.Id));

        await _host.Store.UpdateServersAsync(servers => servers.Single(server => server.Id == _rdp.Id).DeskRegisteredById = _bernd.Id);
        Refused(await SendAsync(HttpMethod.Delete, "/app/api/connections/" + _rdp.Id, token: _host.Token(_chef)), 404, "not_found", null);
        Assert.NotNull(await _host.Store.FindServerByIdAsync(_rdp.Id));

        // What an app registered is an agent, with the same rules: nothing for a server manager nobody named, and "Manage" on it deletes it.
        await _host.Store.UpdateServersAsync(servers => servers.Single(server => server.Id == _rdp.Id).Protocol = ServerProtocol.Agent);
        Refused(await SendAsync(HttpMethod.Delete, "/app/api/connections/" + _rdp.Id, token: _host.Token(_chef)), 404, "not_found", null);
        Refused(await PutAsync(_rdp.Id, new { password = "kurz" }), 400, "invalid", "password");
        Refused(await SendAsync(HttpMethod.Delete, "/app/api/connections/" + _rdp.Id), 403, "forbidden", null);
        await GrantAsync(_rdp.Id, AccessLevel.Manage);
        Assert.Equal(204, (await SendAsync(HttpMethod.Delete, "/app/api/connections/" + _rdp.Id)).Status);
        Assert.Null(await _host.Store.FindServerByIdAsync(_rdp.Id));
    }

    [Fact]
    public async Task An_open_website_ends_when_its_login_changes_and_stays_otherwise()
    {
        var bernd = _host.Token(_bernd);
        var id = (await PostAsync(new { name = "Wiki", protocol = "website", url = "https://wiki.lab/", userName = "u", password = "eins" }, bernd)).Body!["id"]!.GetValue<Guid>();
        var open = _host.Sites.Open(_bernd.Id, await StoredAsync(id));

        await PutAsync(id, new { notes = "x" }, bernd);
        Assert.Same(open, _host.Sites.Open(_bernd.Id, await StoredAsync(id)));
        await PutAsync(id, new { password = "zwei" }, bernd);
        Assert.NotSame(open, _host.Sites.Open(_bernd.Id, await StoredAsync(id)));
    }
}
