using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using FluentFTP.Exceptions;
using Matgate.Files;
using Matgate.Models;
using Matgate.Services;
using Renci.SshNet.Common;
using Xunit;

namespace Matgate.Access.Tests;

// The files of a connection for an app (/app/api/files): the file manager's own endpoints with a device token - who may do what, that nothing is
// written over unasked, and what a failure looks like. Beside them the browser's (/api/files), which stay as they were.
public sealed class AppFilesTests : IAsyncLifetime
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "matgate-files-" + Guid.NewGuid().ToString("N"));
    private readonly MatgateUser _anna = new() { UserName = "anna" };
    private readonly MatgateUser _bernd = new() { UserName = "bernd" };
    private readonly ServerEndpoint _nas = new() { Name = "NAS", Protocol = ServerProtocol.Sftp, Host = "nas", UserName = "demo", Password = "geheim-123", FileRootPath = "/srv" };
    private readonly ServerEndpoint _desktop = new() { Name = "PC", Protocol = ServerProtocol.Rdp, Host = "pc" };
    private FolderGateway _gateway = null!;
    private AppFilesHost _host = null!;
    private string _token = "";

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(OnDisk());
        _gateway = new FolderGateway(_root);
        _host = await AppFilesHost.StartAsync(_gateway);
        await _host.Store.UpdateUsersAsync(users => users.AddRange([_anna, _bernd]));
        await _host.Store.UpdateServersAsync(servers => servers.AddRange([_nas, _desktop]));
        await GrantAsync(_nas, AccessLevel.Connect);
        await GrantAsync(_desktop, AccessLevel.Connect);
        _token = _host.Token(_anna);
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
        Directory.Delete(_root, recursive: true);
    }

    private string OnDisk(params string[] parts) => Path.Combine([_root, "srv", .. parts]);

    private void Put(string content, params string[] parts)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(OnDisk(parts))!);
        File.WriteAllText(OnDisk(parts), content);
    }

    private string Read(params string[] parts) => File.ReadAllText(OnDisk(parts));

    private Task GrantAsync(ServerEndpoint server, AccessLevel level) => _host.Store.UpdateGrantsAsync(grants =>
    {
        grants.RemoveAll(grant => grant.TargetId == server.Id);
        grants.Add(new AccessGrant { TargetKind = AccessTargetKind.Server, TargetId = server.Id, PrincipalKind = AccessPrincipalKind.User, PrincipalId = _anna.Id, Level = level });
    });

    private Task RuleAsync(bool readOnly, string subPath = "") => _host.Store.UpdateUsersAsync(users =>
        users.Single(user => user.Id == _anna.Id).FileAccessRules = [new FileAccessRule { ServerId = _nas.Id, ReadOnly = readOnly, SubPath = subPath }]);

    private string Url(string rest, Guid? server = null) => $"/app/api/files/{server ?? _nas.Id}/{rest}";

    private static string Q(string path) => "?path=" + Uri.EscapeDataString(path);

    private async Task<(int Status, JsonNode? Body)> SendAsync(HttpRequestMessage request)
    {
        using (request)
        {
            using var response = await _host.Http.SendAsync(request);
            var text = await response.Content.ReadAsStringAsync();
            return ((int)response.StatusCode, text.StartsWith('{') ? JsonNode.Parse(text) : null);
        }
    }

    private Task<(int Status, JsonNode? Body)> GetAsync(string rest) => SendAsync(AppFilesHost.Request(HttpMethod.Get, Url(rest), _token));

    private Task<(int Status, JsonNode? Body)> PostAsync(string action, object body) => SendAsync(AppFilesHost.Request(HttpMethod.Post, Url(action), _token, body: body));

    private Task<(int Status, JsonNode? Body)> UploadAsync(string folder, string name, string content, bool? overwrite = null) =>
        PostAsync("upload", AppFilesHost.Upload(folder, name, Encoding.UTF8.GetBytes(content), overwrite));

    private static void Is((int Status, JsonNode? Body) answer, int status, string? code)
    {
        Assert.Equal((status, code), (answer.Status, answer.Body?["code"]?.GetValue<string>()));
        Assert.False(string.IsNullOrWhiteSpace(answer.Body?["error"]?.GetValue<string>()));
    }

    // Every request that changes something, with a body that would work.
    private static readonly string[] Actions = ["upload", "mkdir", "rename", "move", "copy", "delete"];

    public static TheoryData<string> Writes => [.. Actions];

    private static object Body(string action) => action switch
    {
        "upload" => AppFilesHost.Upload("/", "new.txt", "new"u8.ToArray()),
        "mkdir" => new { path = "/", name = "new" },
        "rename" => new { path = "/a.txt", name = "b.txt" },
        "delete" => new { paths = new[] { "/a.txt" } },
        _ => new { paths = new[] { "/a.txt" }, destinationPath = "/into" },
    };

    private async Task<string[]> TreeAsync()
    {
        await Task.Yield();
        return [.. Directory.EnumerateFileSystemEntries(_root, "*", SearchOption.AllDirectories).Select(path => Path.GetRelativePath(_root, path).Replace('\\', '/')).Order(StringComparer.Ordinal)];
    }

    [Fact]
    public void An_app_learns_that_this_MatGate_has_files() => Assert.Contains("files", AppLibrary.Features);

    [Fact]
    public async Task A_folder_is_listed_with_whether_it_may_be_changed()
    {
        Put("12345", "Größe & Maß.txt");
        Directory.CreateDirectory(OnDisk("Bilder"));

        var (status, body) = await GetAsync("list" + Q("/"));

        Assert.Equal(200, status);
        Assert.Equal(("/", "/", false), (body!["path"]!.GetValue<string>(), body["parentPath"]!.GetValue<string>(), body["readOnly"]!.GetValue<bool>()));
        var file = body["entries"]!.AsArray().Single(entry => !entry!["isDirectory"]!.GetValue<bool>())!;
        Assert.Equal(("Größe & Maß.txt", "/Größe & Maß.txt", 5L), (file["name"]!.GetValue<string>(), file["path"]!.GetValue<string>(), file["size"]!.GetValue<long>()));

        await RuleAsync(readOnly: true);
        Assert.True((await GetAsync("list")).Body!["readOnly"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData("Übersicht ß.txt")]
    [InlineData("mit Leerzeichen.txt")]
    [InlineData("#1 100%+1 'x'.txt")]
    [InlineData("%41.txt")]
    public async Task A_name_survives_the_way_there_and_back(string name)
    {
        Assert.Equal(200, (await UploadAsync("/", name, "Grüße")).Status);
        Assert.Equal("Grüße", Read(name));

        using var response = await _host.Http.SendAsync(AppFilesHost.Request(HttpMethod.Get, Url("download" + Q("/" + name)), _token));
        Assert.Equal((HttpStatusCode.OK, (long?)7), (response.StatusCode, response.Content.Headers.ContentLength));
        Assert.Equal("Grüße", await response.Content.ReadAsStringAsync());

        Assert.Equal(200, (await PostAsync("mkdir", new { path = "/", name = "Ordner " + name })).Status);
        Assert.Equal(200, (await PostAsync("move", new { paths = new[] { "/" + name }, destinationPath = "/Ordner " + name })).Status);
        Assert.Equal(200, (await PostAsync("rename", new { path = "/Ordner " + name + "/" + name, name = "neu " + name })).Status);
        Assert.Equal("Grüße", Read("Ordner " + name, "neu " + name));
        Assert.Equal(200, (await PostAsync("delete", new { paths = new[] { "/Ordner " + name } })).Status);
        Assert.Empty(Directory.EnumerateFileSystemEntries(OnDisk()));
    }

    [Fact]
    public async Task An_upload_by_another_client_library_keeps_its_name_too()
    {
        // .NET writes the name twice: encoded for old servers and as filename*.
        var form = new MultipartFormDataContent { { new StringContent("/"), "path" }, { new ByteArrayContent("x"u8.ToArray()), "file", "Übung.txt" } };
        Assert.Equal(200, (await PostAsync("upload", form)).Status);
        Assert.Equal("x", Read("Übung.txt"));
    }

    [Fact]
    public async Task An_empty_file_goes_up_and_comes_down()
    {
        Assert.Equal(200, (await UploadAsync("/", "leer.txt", "")).Status);
        Assert.Equal(0, new FileInfo(OnDisk("leer.txt")).Length);

        using var response = await _host.Http.SendAsync(AppFilesHost.Request(HttpMethod.Get, Url("download" + Q("/leer.txt")), _token));
        Assert.Equal((HttpStatusCode.OK, (long?)0), (response.StatusCode, response.Content.Headers.ContentLength));

        Assert.Equal(200, (await PostAsync("rename", new { path = "/leer.txt", name = "noch leer.txt" })).Status);
        Assert.Equal("", Read("noch leer.txt"));
    }

    [Fact]
    public async Task A_file_of_some_megabytes_arrives_whole()
    {
        var content = new byte[5 * 1024 * 1024 + 17];
        new Random(7).NextBytes(content);
        Assert.Equal(200, (await PostAsync("upload", AppFilesHost.Upload("/", "groß.bin", content))).Status);
        Assert.Equal(content, File.ReadAllBytes(OnDisk("groß.bin")));
        using var response = await _host.Http.SendAsync(AppFilesHost.Request(HttpMethod.Get, Url("download" + Q("/groß.bin")), _token));
        Assert.Equal(content, await response.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task A_download_that_breaks_on_the_way_fails_instead_of_ending_early()
    {
        Put(new string('x', 100_000), "a.txt");
        _gateway.BreakAfter = 1000;
        await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            using var response = await _host.Http.SendAsync(AppFilesHost.Request(HttpMethod.Get, Url("download" + Q("/a.txt")), _token));
            await response.Content.ReadAsByteArrayAsync();
        });
    }

    [Fact]
    public async Task An_upload_replaces_only_what_it_was_told_to()
    {
        Put("alt", "a.txt");
        Directory.CreateDirectory(OnDisk("Ordner"));

        Is(await UploadAsync("/", "a.txt", "neu"), 409, "exists");
        Is(await UploadAsync("/", "a.txt", "neu", overwrite: false), 409, "exists");
        Assert.Equal("alt", Read("a.txt"));

        Assert.Equal(200, (await UploadAsync("/", "a.txt", "neu", overwrite: true)).Status);
        Assert.Equal("neu", Read("a.txt"));

        Is(await UploadAsync("/", "Ordner", "neu", overwrite: true), 409, "exists");
    }

    [Fact]
    public async Task Other_capitals_are_the_same_file_where_the_server_does_not_tell_them_apart()
    {
        Put("alt", "a.txt");
        var answer = await UploadAsync("/", "A.TXT", "neu");
        if (File.Exists(OnDisk("a.TXT"))) // Windows, macOS
        {
            Is(answer, 409, "exists");
            Assert.Equal("alt", Read("a.txt"));
        }
        else
        {
            Assert.Equal(200, answer.Status);
            Assert.Equal(("alt", "neu"), (Read("a.txt"), Read("A.TXT")));
            File.Delete(OnDisk("A.TXT"));
        }

        // And renaming to other capitals keeps the content on both kinds.
        Assert.Equal(200, (await PostAsync("rename", new { path = "/a.txt", name = "A.txt" })).Status);
        Assert.Equal(["A.txt"], Directory.EnumerateFileSystemEntries(OnDisk()).Select(Path.GetFileName));
        Assert.Equal("alt", Read("A.txt"));
    }

    [Fact]
    public async Task A_new_folder_a_new_name_or_a_new_place_never_lands_on_what_is_there()
    {
        Put("a", "a.txt");
        Put("b", "b.txt");
        Put("c", "into", "a.txt");
        var before = await TreeAsync();

        Is(await PostAsync("mkdir", new { path = "/", name = "into" }), 409, "exists");
        Is(await PostAsync("mkdir", new { path = "/", name = "a.txt" }), 409, "exists");
        Is(await PostAsync("rename", new { path = "/a.txt", name = "b.txt" }), 409, "exists");
        Is(await PostAsync("move", new { paths = new[] { "/b.txt", "/a.txt" }, destinationPath = "/into" }), 409, "exists");
        Is(await PostAsync("copy", new { paths = new[] { "/a.txt" }, destinationPath = "/into" }), 409, "exists");
        Is(await PostAsync("copy", new { paths = new[] { "/a.txt" }, destinationPath = "/", overwrite = true }), 409, "exists");

        // "b.txt" could have moved, but nothing begins before everything was looked at.
        Assert.Equal(before, await TreeAsync());
        Assert.Equal(("a", "b", "c"), (Read("a.txt"), Read("b.txt"), Read("into", "a.txt")));

        Assert.Equal(200, (await PostAsync("copy", new { paths = new[] { "/a.txt" }, destinationPath = "/into", overwrite = true })).Status);
        Assert.Equal(("a", "a"), (Read("a.txt"), Read("into", "a.txt")));
    }

    [Fact]
    public async Task A_folder_is_copied_moved_and_deleted_with_what_is_in_it_but_not_into_itself()
    {
        Put("x", "Ordner", "innen", "x.txt");
        Directory.CreateDirectory(OnDisk("into"));

        Is(await PostAsync("copy", new { paths = new[] { "/Ordner" }, destinationPath = "/Ordner/innen" }), 400, null);
        Is(await PostAsync("move", new { paths = new[] { "/Ordner" }, destinationPath = "/Ordner" }), 400, null);

        Assert.Equal(200, (await PostAsync("copy", new { paths = new[] { "/Ordner" }, destinationPath = "/into" })).Status);
        Assert.Equal("x", Read("into", "Ordner", "innen", "x.txt"));
        Assert.Equal(200, (await PostAsync("delete", new { paths = new[] { "/Ordner" } })).Status);
        Assert.False(Directory.Exists(OnDisk("Ordner")));
        Assert.Equal(200, (await PostAsync("move", new { paths = new[] { "/into/Ordner" }, destinationPath = "/" })).Status);
        Assert.Equal("x", Read("Ordner", "innen", "x.txt"));
        Assert.False(Directory.Exists(OnDisk("into", "Ordner")));
        // Where it is already, there is nothing to move.
        Assert.Equal(200, (await PostAsync("move", new { paths = new[] { "/Ordner" }, destinationPath = "/" })).Status);
        Assert.Equal("x", Read("Ordner", "innen", "x.txt"));
    }

    [Fact]
    public async Task What_is_not_there_is_not_found()
    {
        Directory.CreateDirectory(OnDisk("into"));
        Put("a", "a.txt");
        Is(await GetAsync("list" + Q("/fehlt")), 404, "notFound");
        Is(await GetAsync("download" + Q("/fehlt.txt")), 404, "notFound");
        Is(await UploadAsync("/fehlt", "a.txt", "a"), 404, "notFound");
        Is(await PostAsync("mkdir", new { path = "/fehlt", name = "a" }), 404, "notFound");
        Is(await PostAsync("rename", new { path = "/fehlt.txt", name = "a" }), 404, "notFound");
        Is(await PostAsync("move", new { paths = new[] { "/fehlt.txt" }, destinationPath = "/into" }), 404, "notFound");
        Is(await PostAsync("move", new { paths = new[] { "/a.txt" }, destinationPath = "/fehlt" }), 404, "notFound");
        Is(await PostAsync("copy", new { paths = new[] { "/fehlt.txt" }, destinationPath = "/into" }), 404, "notFound");
        Is(await PostAsync("delete", new { paths = new[] { "/a.txt", "/fehlt.txt" } }), 404, "notFound");
        Assert.Equal("a", Read("a.txt"));
    }

    [Fact]
    public async Task What_makes_no_sense_is_refused_with_words()
    {
        Directory.CreateDirectory(OnDisk("Ordner"));
        Put("a", "a.txt");
        Is(await GetAsync("download" + Q("/Ordner")), 400, null);
        Is(await GetAsync("download" + Q("/")), 400, null);
        Is(await PostAsync("delete", new { paths = new[] { "/" } }), 400, null);
        Is(await PostAsync("mkdir", new { path = "/", name = "a/b" }), 400, null);
        Is(await PostAsync("mkdir", new { path = "/", name = ".." }), 400, null);
        Is(await UploadAsync("/", "..", "x"), 400, null);
        Is(await PostAsync("rename", new { path = "/a.txt", name = "../b.txt" }), 400, null);
        Is(await PostAsync("delete", new StringContent("{ not json", Encoding.UTF8, "application/json")), 400, null);
        Is(await PostAsync("upload", new { path = "/" }), 400, null);
        // MatGate would take " a.txt" for "a.txt": it must not delete another file than the one that was meant.
        Is(await PostAsync("delete", new { paths = new[] { "/ a.txt" } }), 400, null);
        Is(await PostAsync("rename", new { path = "/ a.txt", name = "b.txt" }), 400, null);
        Is(await GetAsync("list" + Q("/Ordner/../..")), 400, null);
        Is(await SendAsync(AppFilesHost.Request(HttpMethod.Get, Url("list", _desktop.Id), _token)), 400, null);
        Assert.Equal("a", Read("a.txt"));
    }

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task Read_only_reads_and_changes_nothing(string action)
    {
        Put("a", "a.txt");
        Directory.CreateDirectory(OnDisk("into"));
        await RuleAsync(readOnly: true);
        var before = await TreeAsync();

        Is(await PostAsync(action, Body(action)), 403, "readOnly");
        Assert.Equal(before, await TreeAsync());
        using var response = await _host.Http.SendAsync(AppFilesHost.Request(HttpMethod.Get, Url("download" + Q("/a.txt")), _token));
        Assert.Equal("a", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task Whoever_is_confined_to_a_folder_stays_in_it(string action)
    {
        Put("oben", "a.txt");
        Put("geheim", "Andere", "geheim.txt");
        Put("a", "Anna", "a.txt");
        Directory.CreateDirectory(OnDisk("Anna", "into"));
        await RuleAsync(readOnly: false, "Anna");

        Assert.Equal(["a.txt", "into"], (await GetAsync("list")).Body!["entries"]!.AsArray().Select(entry => entry!["name"]!.GetValue<string>()).Order());
        Is(await GetAsync("list" + Q("/../Andere")), 400, null);
        Is(await GetAsync("download" + Q("/Andere/geheim.txt")), 404, "notFound");

        Assert.Equal(200, (await PostAsync(action, Body(action))).Status);
        Assert.Equal(("oben", "geheim"), (Read("a.txt"), Read("Andere", "geheim.txt")));
        Assert.Equal(["Anna", "Andere", "a.txt"], Directory.EnumerateFileSystemEntries(OnDisk()).Select(Path.GetFileName).OrderByDescending(name => name, StringComparer.Ordinal).Select(name => name!).OrderBy(name => name == "Anna" ? 0 : name == "Andere" ? 1 : 2));
    }

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task A_connection_of_somebody_else_is_not_there(string action)
    {
        Put("a", "a.txt");
        var before = await TreeAsync();
        var token = _host.Token(_bernd);
        Is(await SendAsync(AppFilesHost.Request(HttpMethod.Post, Url(action), token, body: Body(action))), 404, "notFound");
        Is(await SendAsync(AppFilesHost.Request(HttpMethod.Get, Url("list"), token)), 404, "notFound");
        Is(await SendAsync(AppFilesHost.Request(HttpMethod.Get, Url("download" + Q("/a.txt")), token)), 404, "notFound");
        Is(await SendAsync(AppFilesHost.Request(HttpMethod.Get, Url("list", Guid.NewGuid()), _token)), 404, "notFound");
        Assert.Equal(before, await TreeAsync());
    }

    [Fact]
    public async Task An_app_needs_Connect_and_a_connection_that_is_switched_on()
    {
        await GrantAsync(_nas, AccessLevel.ReadOnly);
        Is(await GetAsync("list"), 404, "notFound");
        await GrantAsync(_nas, AccessLevel.Connect);
        Assert.Equal(200, (await GetAsync("list")).Status);
        await _host.Store.UpdateServersAsync(servers => servers.Single(server => server.Id == _nas.Id).IsEnabled = false);
        Is(await GetAsync("list"), 404, "notFound");
    }

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task The_cookie_opens_only_the_browser_s_door_and_the_token_only_the_app_s(string action)
    {
        Put("a", "a.txt");
        Directory.CreateDirectory(OnDisk("into"));
        var before = await TreeAsync();
        var cookie = await _host.CookieAsync(_anna);
        var web = $"/api/files/{_nas.Id}/";

        // No token, a wrong one, MatDesk's (another app's), the cookie with its CSRF header: signed out, all of them.
        Assert.Equal(401, (await SendAsync(AppFilesHost.Request(HttpMethod.Post, Url(action), body: Body(action)))).Status);
        Assert.Equal(401, (await SendAsync(AppFilesHost.Request(HttpMethod.Post, Url(action), _token + "x", body: Body(action)))).Status);
        Assert.Equal(401, (await SendAsync(AppFilesHost.Request(HttpMethod.Post, Url(action), _host.Token(_anna, "thixdesk"), body: Body(action)))).Status);
        Assert.Equal(401, (await SendAsync(AppFilesHost.Request(HttpMethod.Post, Url(action), cookie: cookie, csrf: AppFilesHost.Csrf, body: Body(action)))).Status);
        Assert.Equal(401, (await SendAsync(AppFilesHost.Request(HttpMethod.Get, Url("list"), cookie: cookie, csrf: AppFilesHost.Csrf))).Status);

        // The token at the browser's door: sent to the sign-in like anybody.
        Assert.Equal(302, (await SendAsync(AppFilesHost.Request(HttpMethod.Post, web + action, _token, body: Body(action)))).Status);
        Assert.Equal(302, (await SendAsync(AppFilesHost.Request(HttpMethod.Get, web + "list", _token))).Status);

        // The browser without the CSRF header, also with a token beside its cookie.
        Assert.Equal(400, (await SendAsync(AppFilesHost.Request(HttpMethod.Post, web + action, cookie: cookie, body: Body(action)))).Status);
        Assert.Equal(400, (await SendAsync(AppFilesHost.Request(HttpMethod.Post, web + action, _token, cookie, body: Body(action)))).Status);
        Assert.Equal(before, await TreeAsync());

        Assert.Equal(200, (await SendAsync(AppFilesHost.Request(HttpMethod.Post, web + action, cookie: cookie, csrf: AppFilesHost.Csrf, body: Body(action)))).Status);
        Assert.NotEqual(before, await TreeAsync());
    }

    // Every address of the browser's file manager that writes - renaming was the one without the guard.
    [Theory]
    [InlineData("upload")]
    [InlineData("mkdir")]
    [InlineData("rename")]
    [InlineData("move")]
    [InlineData("copy")]
    [InlineData("copy-to")]
    [InlineData("delete")]
    [InlineData("zip")]
    [InlineData("extract")]
    [InlineData("create-file")]
    [InlineData("")]
    public async Task Read_only_holds_in_the_browser_for_everything_that_writes(string action)
    {
        Put("a", "a.txt");
        Put("a", "a.zip");
        Directory.CreateDirectory(OnDisk("into"));
        await RuleAsync(readOnly: true);
        var before = await TreeAsync();
        var cookie = await _host.CookieAsync(_anna);
        object body = action switch
        {
            "copy-to" => new { paths = new[] { "/a.txt" }, targetServerId = _nas.Id, targetPath = "/into" },
            "zip" => new { paths = new[] { "/a.txt" }, destinationPath = "/", archiveName = "b.zip" },
            "extract" => new { path = "/a.zip", destinationPath = "/into" },
            "create-file" => new { path = "/", name = "b.txt" },
            _ => Body(action),
        };
        var request = action.Length == 0
            ? AppFilesHost.Request(HttpMethod.Delete, $"/api/files/{_nas.Id}?path=/a.txt", cookie: cookie, csrf: AppFilesHost.Csrf)
            : AppFilesHost.Request(HttpMethod.Post, $"/api/files/{_nas.Id}/{action}", cookie: cookie, csrf: AppFilesHost.Csrf, body: body);

        var (status, answer) = await SendAsync(request);

        Assert.Equal(403, status);
        Assert.Null(answer!["code"]);
        Assert.Equal(before, await TreeAsync());
    }

    [Fact]
    public async Task The_browser_s_answers_stay_as_they_were()
    {
        Put("alt", "a.txt");
        var cookie = await _host.CookieAsync(_anna);
        Task<(int Status, JsonNode? Body)> Web(HttpMethod method, string rest, object? body = null) =>
            SendAsync(AppFilesHost.Request(method, $"/api/files/{_nas.Id}/{rest}", cookie: cookie, csrf: AppFilesHost.Csrf, body: body));

        Assert.False((await Web(HttpMethod.Get, "list")).Body!.AsObject().ContainsKey("readOnly"));
        // An upload replaces, an empty one is none.
        Assert.Equal(200, (await Web(HttpMethod.Post, "upload", AppFilesHost.Upload("/", "a.txt", "neu"u8.ToArray()))).Status);
        Assert.Equal("neu", Read("a.txt"));
        Is(await Web(HttpMethod.Post, "upload", AppFilesHost.Upload("/", "leer.txt", [])), 400, null);
        Is(await SendAsync(AppFilesHost.Request(HttpMethod.Get, $"/api/files/{Guid.NewGuid()}/list", cookie: cookie)), 404, null);
        // A file whose server says with an exception of its own that it is no folder (SFTP) can be renamed.
        var renamed = await Web(HttpMethod.Post, "rename", new { path = "/a.txt", name = "b.txt" });
        Assert.Equal((200, "b.txt"), (renamed.Status, renamed.Body!["name"]!.GetValue<string>()));
        Assert.Equal("neu", Read("b.txt"));
    }

    public static TheoryData<Exception, int, string?> Failures => new()
    {
        { new SshAuthenticationException("Permission denied (password)."), 400, "signIn" },
        { new FtpAuthenticationException("530", "Login incorrect."), 400, "signIn" },
        { new RemoteFileException(RemoteFileFailure.SignIn, "SMB-Anmeldung fehlgeschlagen: STATUS_LOGON_FAILURE"), 400, "signIn" },
        { new SocketException((int)SocketError.ConnectionRefused), 400, "unreachable" },
        { new SshOperationTimeoutException("Connection timed out."), 400, "unreachable" },
        { new HttpRequestException("Connection refused", new SocketException((int)SocketError.ConnectionRefused)), 400, "unreachable" },
        { new HttpRequestException("The SSL connection could not be established", new System.Security.Authentication.AuthenticationException("untrusted")), 400, null },
        { new FtpException("Error while reading", new FtpCommandException("550", "No such file or directory.")), 404, "notFound" },
        { new FtpCommandException("550", "Permission denied."), 400, null },
        { new SftpPermissionDeniedException("Permission denied"), 400, null },
        { new RemoteFileException(RemoteFileFailure.Exists, "MKCOL"), 409, "exists" },
        { new FormatException("something odd"), 400, null },
    };

    [Theory]
    [MemberData(nameof(Failures))]
    public async Task A_failure_of_the_server_behind_is_said_and_never_a_500(Exception failure, int status, string? code)
    {
        _gateway.Failure = failure;
        Is(await GetAsync("list"), status, code);
        Is(await GetAsync("download" + Q("/a.txt")), status, code);
        foreach (var action in Actions)
        {
            Is(await PostAsync(action, Body(action)), status, code);
        }
    }

    [Fact]
    public async Task What_an_app_changes_is_in_the_log_without_a_password()
    {
        Put("a", "a.txt");
        await GetAsync("list");
        Assert.DoesNotContain(_host.Log.Lines, line => line.StartsWith("App files", StringComparison.Ordinal));

        await PostAsync("rename", Body("rename"));
        var line = Assert.Single(_host.Log.Lines, line => line.StartsWith("App files", StringComparison.Ordinal));
        Assert.Equal("App files rename: anna (matgate-ios on Test iPhone) on NAS.", line);
        Assert.DoesNotContain(_host.Log.Lines, line => line.Contains("geheim-123", StringComparison.Ordinal) || line.Contains(_token, StringComparison.Ordinal));
    }
}
