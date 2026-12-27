using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Matgate.Files;
using Matgate.Models;
using Matgate.Services;
using Renci.SshNet;
using Xunit;

namespace Matgate.Access.Tests;

// /app/api/files with MatGate's own clients against real servers (SFTP, FTP, SMB, WebDAV): the whole way of an app through MatGate. Only where
// MATGATE_LIVE_FILES (the host) and MATGATE_LIVE_FILES_PASSWORD are set; the servers are throwaways with an account "demo" on the ports below.
public sealed class LiveAppFilesTests
{
    private const int Sftp = 14861;
    private const int Ftp = 14862;
    private const int FtpTlsOnly = 14863;
    private const int Smb = 14864;
    private const int DavDigest = 14865;
    private const int DavTls = 14866;
    private const int Dav = 14867;
    private const string Folder = "matgate-app-files";

    private static readonly string? Host = Environment.GetEnvironmentVariable("MATGATE_LIVE_FILES");
    private static readonly string? Password = Environment.GetEnvironmentVariable("MATGATE_LIVE_FILES_PASSWORD");

    private sealed class LiveTheoryAttribute : TheoryAttribute
    {
        public LiveTheoryAttribute()
        {
            if (string.IsNullOrEmpty(Host) || string.IsNullOrEmpty(Password))
            {
                Skip = "MATGATE_LIVE_FILES and MATGATE_LIVE_FILES_PASSWORD are not set.";
            }
        }
    }

    private static ServerEndpoint Server(ServerProtocol protocol, int port, string root) => new()
    {
        Name = protocol + " " + port,
        Protocol = protocol,
        Host = port switch { Dav or DavDigest => "http://" + Host + ":" + port, DavTls => "https://" + Host + ":" + port, _ => Host ?? "" },
        Port = port,
        UserName = "demo",
        Password = Password ?? "",
        FileRootPath = root,
        IgnoreCertificate = port == DavTls,
    };

    private sealed class Session(AppFilesHost host, string token, Guid server) : IAsyncDisposable
    {
        public AppFilesHost Host => host;

        public static async Task<Session> OpenAsync(ServerEndpoint server)
        {
            var host = await AppFilesHost.StartAsync();
            var user = new MatgateUser { UserName = "anna", IsAdmin = true };
            await host.Store.UpdateUsersAsync(users => users.Add(user));
            await host.Store.UpdateServersAsync(servers => servers.Add(server));
            return new Session(host, host.Token(user), server.Id);
        }

        public async Task<(int Status, string? Code, JsonNode? Body)> SendAsync(HttpMethod method, string rest, object? body = null)
        {
            using var request = AppFilesHost.Request(method, $"/app/api/files/{server}/{rest}", token, body: body);
            using var response = await host.Http.SendAsync(request);
            var text = await response.Content.ReadAsStringAsync();
            var json = text.StartsWith('{') ? JsonNode.Parse(text) : null;
            return ((int)response.StatusCode, json?["code"]?.GetValue<string>(), json);
        }

        public Task<(int Status, string? Code, JsonNode? Body)> ListAsync(string path) => SendAsync(HttpMethod.Get, "list?path=" + Uri.EscapeDataString(path));

        public Task<(int Status, string? Code, JsonNode? Body)> PostAsync(string action, object body) => SendAsync(HttpMethod.Post, action, body);

        public async Task DoneAsync(string action, object body)
        {
            var (status, _, answer) = await PostAsync(action, body);
            Assert.True(status == 200, $"{action}: {status} {answer}");
        }

        public async Task<string[]> NamesAsync(string path)
        {
            var (status, _, body) = await ListAsync(path);
            Assert.True(status == 200, $"list {path}: {status} {body}");
            return [.. body!["entries"]!.AsArray().Select(entry => entry!["name"]!.GetValue<string>()).Order(StringComparer.Ordinal)];
        }

        public async Task<(int Status, byte[] Content)> DownloadAsync(string path)
        {
            using var request = AppFilesHost.Request(HttpMethod.Get, $"/app/api/files/{server}/download?path=" + Uri.EscapeDataString(path), token);
            using var response = await host.Http.SendAsync(request);
            return ((int)response.StatusCode, await response.Content.ReadAsByteArrayAsync());
        }

        public ValueTask DisposeAsync() => host.DisposeAsync();
    }

    [LiveTheory]
    [InlineData(ServerProtocol.Sftp, Sftp, "/data")]
    [InlineData(ServerProtocol.Ftp, Ftp, "/ftp/demo")]
    [InlineData(ServerProtocol.Smb, Smb, "Data")]
    [InlineData(ServerProtocol.WebDav, Dav, "")]
    [InlineData(ServerProtocol.WebDav, DavTls, "")]
    public async Task An_app_works_with_the_files_of_a_real_server(ServerProtocol protocol, int port, string root)
    {
        await using var app = await Session.OpenAsync(Server(protocol, port, root));
        var own = $"{Folder}-{Guid.NewGuid().ToString("N")[..8]}";
        await app.DoneAsync("mkdir", new { path = "/", name = own });
        var at = "/" + own;
        try
        {
            // The FTP library of MatGate cannot do "%41" (RemoteFiles.FtpPath); that it is refused is below.
            string[] names = ["Übersicht ß.txt", "#1 100%+1 'x'.txt", port == Ftp ? "100 % +.txt" : "%41.txt"];
            foreach (var name in names)
            {
                await app.DoneAsync("upload", AppFilesHost.Upload(at, name, Encoding.UTF8.GetBytes("Grüße " + name)));
            }

            await app.DoneAsync("upload", AppFilesHost.Upload(at, "leer.txt", []));
            Assert.Equal<IEnumerable<string>>(names.Append("leer.txt").Order(StringComparer.Ordinal).ToArray(), await app.NamesAsync(at));
            Assert.Equal((200, 0), ((await app.DownloadAsync(at + "/leer.txt")).Status, (await app.DownloadAsync(at + "/leer.txt")).Content.Length));

            var content = new byte[4 * 1024 * 1024 + 123];
            new Random(11).NextBytes(content);
            await app.DoneAsync("upload", AppFilesHost.Upload(at, "groß.bin", content));
            Assert.Equal(SHA256.HashData(content), SHA256.HashData((await app.DownloadAsync(at + "/groß.bin")).Content));

            // Over what is there: only when told to.
            Assert.Equal((409, "exists"), Short(await app.PostAsync("upload", AppFilesHost.Upload(at, names[0], "neu"u8.ToArray(), overwrite: false))));
            Assert.Equal("Grüße " + names[0], Encoding.UTF8.GetString((await app.DownloadAsync(at + "/" + names[0])).Content));
            await app.DoneAsync("upload", AppFilesHost.Upload(at, names[0], "neu"u8.ToArray(), overwrite: true));
            Assert.Equal("neu", Encoding.UTF8.GetString((await app.DownloadAsync(at + "/" + names[0])).Content));

            await app.DoneAsync("mkdir", new { path = at, name = "Ordner ä" });
            Assert.Equal((409, "exists"), Short(await app.PostAsync("mkdir", new { path = at, name = "Ordner ä" })));
            Assert.Equal((409, "exists"), Short(await app.PostAsync("rename", new { path = at + "/" + names[1], name = names[2] })));

            // A renamed file stays a file, with its content; also with only other capitals.
            await app.DoneAsync("rename", new { path = at + "/" + names[1], name = "umbenannt ü.txt" });
            await app.DoneAsync("rename", new { path = at + "/umbenannt ü.txt", name = "Umbenannt ü.txt" });
            Assert.Equal("Grüße " + names[1], Encoding.UTF8.GetString((await app.DownloadAsync(at + "/Umbenannt ü.txt")).Content));
            Assert.DoesNotContain(names[1], await app.NamesAsync(at));

            await app.DoneAsync("move", new { paths = new[] { at + "/Umbenannt ü.txt", at + "/leer.txt" }, destinationPath = at + "/Ordner ä" });
            Assert.Equal<IEnumerable<string>>(new[] { "Umbenannt ü.txt", "leer.txt" }, await app.NamesAsync(at + "/Ordner ä"));
            await app.DoneAsync("mkdir", new { path = at, name = "Ziel" });
            await app.DoneAsync("copy", new { paths = new[] { at + "/Ordner ä" }, destinationPath = at + "/Ziel" });
            Assert.Equal((409, "exists"), Short(await app.PostAsync("copy", new { paths = new[] { at + "/Ordner ä" }, destinationPath = at + "/Ziel" })));
            await app.DoneAsync("rename", new { path = at + "/Ordner ä", name = "Ordner 2" });
            Assert.Equal<IEnumerable<string>>(new[] { "Umbenannt ü.txt", "leer.txt" }, await app.NamesAsync(at + "/Ordner 2"));
            Assert.Equal<IEnumerable<string>>(new[] { "Umbenannt ü.txt", "leer.txt" }, await app.NamesAsync(at + "/Ziel/Ordner ä"));

            if (port == Ftp)
            {
                await app.DoneAsync("upload", AppFilesHost.Upload(at, "A.txt", "A"u8.ToArray()));
                Assert.Equal((400, (string?)null), Short(await app.PostAsync("upload", AppFilesHost.Upload(at, "%41.txt", "x"u8.ToArray(), overwrite: true))));
                Assert.Equal("A", Encoding.UTF8.GetString((await app.DownloadAsync(at + "/A.txt")).Content));
            }

            foreach (var answer in new[]
            {
                await app.ListAsync(at + "/fehlt"),
                await app.PostAsync("upload", AppFilesHost.Upload(at + "/fehlt", "x.txt", "x"u8.ToArray())),
                await app.PostAsync("rename", new { path = at + "/fehlt.txt", name = "x" }),
                await app.PostAsync("delete", new { paths = new[] { at + "/fehlt.txt" } }),
            })
            {
                Assert.Equal((404, "notFound"), Short(answer));
            }

            Assert.Equal(404, (await app.DownloadAsync(at + "/fehlt.txt")).Status);
            Assert.Equal(400, (await app.DownloadAsync(at + "/Ziel")).Status);
            Assert.NotEqual(200, (await app.ListAsync(at + "/groß.bin")).Status);
        }
        finally
        {
            await app.DoneAsync("delete", new { paths = new[] { at } });
        }

        Assert.DoesNotContain(own, await app.NamesAsync("/"));
        Assert.DoesNotContain(app.Host.Log.Lines, line => line.Contains(Password!, StringComparison.Ordinal));
    }

    private static (int, string?) Short((int Status, string? Code, JsonNode? Body) answer) => (answer.Status, answer.Code);

    [LiveTheory]
    [InlineData(ServerProtocol.Sftp, Sftp, "/data")]
    [InlineData(ServerProtocol.Ftp, Ftp, "")]
    [InlineData(ServerProtocol.Smb, Smb, "Data")]
    [InlineData(ServerProtocol.WebDav, Dav, "")]
    public async Task A_wrong_password_and_a_port_where_nobody_listens_are_told_apart(ServerProtocol protocol, int port, string root)
    {
        var refused = Server(protocol, port, root);
        refused.Password = "not-the-password";
        await using (var app = await Session.OpenAsync(refused))
        {
            Assert.Equal((400, "signIn"), Short(await app.ListAsync("/")));
            Assert.Equal((400, "signIn"), Short(await app.PostAsync("upload", AppFilesHost.Upload("/", "x.txt", "x"u8.ToArray()))));
        }

        var nobody = Server(protocol, port, root);
        nobody.Port = 14899;
        nobody.Host = nobody.Host.Replace(":" + port, ":14899", StringComparison.Ordinal);
        await using (var app = await Session.OpenAsync(nobody))
        {
            Assert.Equal((400, "unreachable"), Short(await app.ListAsync("/")));
        }
    }

    // What MatGate's clients cannot do is said, never a 500.
    [LiveTheory]
    [InlineData(ServerProtocol.Ftp, FtpTlsOnly)]
    [InlineData(ServerProtocol.WebDav, DavDigest)]
    public async Task A_server_that_wants_more_than_MatGate_speaks_refuses_the_sign_in(ServerProtocol protocol, int port)
    {
        await using var app = await Session.OpenAsync(Server(protocol, port, ""));
        Assert.Equal((400, "signIn"), Short(await app.ListAsync("/")));
    }

    [LiveTheory]
    [InlineData(ServerProtocol.WebDav, DavTls)]
    public async Task A_certificate_nobody_trusts_is_no_server_that_is_away(ServerProtocol protocol, int port)
    {
        var server = Server(protocol, port, "");
        server.IgnoreCertificate = false;
        await using var app = await Session.OpenAsync(server);
        var answer = await app.ListAsync("/");
        Assert.Equal((400, (string?)null), Short(answer));
        Assert.False(string.IsNullOrWhiteSpace(answer.Body!["error"]!.GetValue<string>()));
    }

    // Names with a dot in front, which many FTP servers do not list unasked: they go along, and a folder with them can be deleted.
    [LiveTheory]
    [InlineData(ServerProtocol.Sftp, Sftp, "/data")]
    [InlineData(ServerProtocol.Ftp, Ftp, "/ftp/demo")]
    [InlineData(ServerProtocol.Smb, Smb, "Data")]
    [InlineData(ServerProtocol.WebDav, Dav, "")]
    [InlineData(ServerProtocol.WebDav, DavTls, "")]
    public async Task A_folder_takes_its_hidden_files_along(ServerProtocol protocol, int port, string root)
    {
        await using var app = await Session.OpenAsync(Server(protocol, port, root));
        var at = $"/{Folder}-{Guid.NewGuid().ToString("N")[..8]}";
        await app.DoneAsync("mkdir", new { path = "/", name = at[1..] });
        try
        {
            await app.DoneAsync("mkdir", new { path = at, name = "site" });
            await app.DoneAsync("mkdir", new { path = at + "/site", name = ".git" });
            foreach (var name in new[] { "/site/start.html", "/site/.versteckt", "/site/.git/.head" })
            {
                await app.DoneAsync("upload", AppFilesHost.Upload(at + name[..name.LastIndexOf('/')], name[(name.LastIndexOf('/') + 1)..], Encoding.UTF8.GetBytes(name)));
            }

            await app.DoneAsync("mkdir", new { path = at, name = "Ziel" });
            await app.DoneAsync("copy", new { paths = new[] { at + "/site" }, destinationPath = at + "/Ziel" });
            await app.DoneAsync("rename", new { path = at + "/site", name = "Seite" });
            foreach (var place in new[] { at + "/Seite", at + "/Ziel/site" })
            {
                Assert.Equal<IEnumerable<string>>(new[] { ".git", ".versteckt", "start.html" }, await app.NamesAsync(place));
                Assert.Equal("/site/.git/.head", Encoding.UTF8.GetString((await app.DownloadAsync(place + "/.git/.head")).Content));
            }

            await app.DoneAsync("delete", new { paths = new[] { at + "/Seite" } });
            Assert.Equal<IEnumerable<string>>(new[] { "Ziel" }, await app.NamesAsync(at));
        }
        finally
        {
            await app.DoneAsync("delete", new { paths = new[] { at } });
        }
    }

    // The servers' own rename, without the endpoints around it. WebDAV behind a proxy that ends TLS may refuse it: then false, and nothing changed.
    [LiveTheory]
    [InlineData(ServerProtocol.Sftp, Sftp, "/data", true)]
    [InlineData(ServerProtocol.Ftp, Ftp, "/ftp/demo", true)]
    [InlineData(ServerProtocol.Smb, Smb, "Data", true)]
    [InlineData(ServerProtocol.WebDav, Dav, "", true)]
    [InlineData(ServerProtocol.WebDav, DavTls, "", null)]
    public async Task A_server_renames_itself_and_replaces_nothing(ServerProtocol protocol, int port, string root, bool? can)
    {
        var target = FileTargets.Of(Server(protocol, port, root));
        var own = $"{Folder}-{Guid.NewGuid().ToString("N")[..8]}";
        var at = "/" + own;
        async Task<string[]> NamesAsync(string path) => [.. (await RemoteFiles.ListAsync(target, path)).Entries.Select(entry => entry.Name).Order(StringComparer.Ordinal)];
        await RemoteFiles.CreateDirectoryAsync(target, "/", own);
        try
        {
            foreach (var name in new[] { "a ä.txt", "b.txt", ".versteckt" })
            {
                await RemoteFiles.UploadAsync(target, at, new MemoryStream(Encoding.UTF8.GetBytes(name)), name);
            }

            await RemoteFiles.CreateDirectoryAsync(target, at, "Ordner 1");
            await RemoteFiles.UploadAsync(target, at + "/Ordner 1", new MemoryStream([1, 2, 3]), "c.txt");

            foreach (var there in new[] { "/b.txt", "/.versteckt", "/Ordner 1" })
            {
                var refused = await Assert.ThrowsAsync<RemoteFileException>(() => RemoteFiles.RenameAsync(target, at + "/a ä.txt", at + there));
                Assert.Equal(RemoteFileFailure.Exists, refused.Failure);
            }

            var missing = await Assert.ThrowsAsync<RemoteFileException>(() => RemoteFiles.RenameAsync(target, at + "/fehlt", at + "/x"));
            Assert.Equal(RemoteFileFailure.NotFound, missing.Failure);
            Assert.Equal<IEnumerable<string>>(new[] { ".versteckt", "Ordner 1", "a ä.txt", "b.txt" }, await NamesAsync(at));

            var renamed = await RemoteFiles.RenameAsync(target, at + "/a ä.txt", at + "/Ordner 1/A ü.txt");
            Assert.Equal(can ?? renamed, renamed);
            Assert.Equal(renamed, await RemoteFiles.RenameAsync(target, at + "/Ordner 1", at + "/ordner 1"));
            Assert.Equal<IEnumerable<string>>(renamed ? [".versteckt", "b.txt", "ordner 1"] : [".versteckt", "Ordner 1", "a ä.txt", "b.txt"], await NamesAsync(at));
            Assert.Equal<IEnumerable<string>>(renamed ? ["A ü.txt", "c.txt"] : ["c.txt"], await NamesAsync(at + (renamed ? "/ordner 1" : "/Ordner 1")));
        }
        finally
        {
            await RemoteFiles.DeleteAsync(target, at);
        }
    }

    // SFTP: a link reads as what it leads to, and deleting it leaves that alone.
    [LiveTheory]
    [InlineData("/data")]
    public async Task A_symbolic_link_is_read_through_and_deleted_itself(string root)
    {
        await using var app = await Session.OpenAsync(Server(ServerProtocol.Sftp, Sftp, root));
        var own = $"{Folder}-{Guid.NewGuid().ToString("N")[..8]}";
        await app.DoneAsync("mkdir", new { path = "/", name = own });
        try
        {
            await app.DoneAsync("mkdir", new { path = "/" + own, name = "echt" });
            await app.DoneAsync("upload", AppFilesHost.Upload("/" + own + "/echt", "a.txt", Encoding.UTF8.GetBytes(new string('x', 5000))));
            using (var client = new SftpClient(Host!, Sftp, "demo", Password!))
            {
                client.Connect();
                client.SymbolicLink($"{root}/{own}/echt", $"{root}/{own}/ordnerlink");
                client.SymbolicLink($"{root}/{own}/echt/a.txt", $"{root}/{own}/dateilink");
            }

            Assert.Equal(5000, (await app.DownloadAsync($"/{own}/dateilink")).Content.Length);
            await app.DoneAsync("copy", new { paths = new[] { $"/{own}/dateilink" }, destinationPath = $"/{own}/echt" });
            Assert.Equal(5000, (await app.DownloadAsync($"/{own}/echt/dateilink")).Content.Length);
            Assert.Equal<IEnumerable<string>>(new[] { "a.txt", "dateilink" }, await app.NamesAsync($"/{own}/ordnerlink"));
            await app.DoneAsync("mkdir", new { path = "/" + own, name = "mit Link" });
            using (var client = new SftpClient(Host!, Sftp, "demo", Password!))
            {
                client.Connect();
                client.SymbolicLink($"{root}/{own}/echt", $"{root}/{own}/mit Link/ordnerlink");
                client.SymbolicLink($"{root}/{own}/echt/a.txt", $"{root}/{own}/mit Link/dateilink");
            }

            // A folder with a link to a folder is not copied - the link could lead to anywhere -, but renamed with the link as it is; so is a link.
            Assert.Equal((400, (string?)null), Short(await app.PostAsync("copy", new { paths = new[] { $"/{own}/mit Link" }, destinationPath = $"/{own}/echt" })));
            Assert.Equal<IEnumerable<string>>(new[] { "a.txt", "dateilink" }, await app.NamesAsync($"/{own}/echt"));
            await app.DoneAsync("rename", new { path = $"/{own}/mit Link", name = "umbenannt" });
            await app.DoneAsync("rename", new { path = $"/{own}/umbenannt", name = "mit Link" });
            Assert.Equal<IEnumerable<string>>(new[] { "dateilink", "ordnerlink" }, await app.NamesAsync($"/{own}/mit Link"));
            await app.DoneAsync("rename", new { path = $"/{own}/ordnerlink", name = "Link 2" });
            await app.DoneAsync("rename", new { path = $"/{own}/Link 2", name = "ordnerlink" });
            Assert.Equal<IEnumerable<string>>(new[] { "dateilink", "echt", "mit Link", "ordnerlink" }, await app.NamesAsync("/" + own));

            // The links alone, and links in a folder that is deleted.
            await app.DoneAsync("delete", new { paths = new[] { $"/{own}/ordnerlink", $"/{own}/dateilink", $"/{own}/mit Link" } });
            Assert.Equal<IEnumerable<string>>(new[] { "a.txt", "dateilink" }, await app.NamesAsync($"/{own}/echt"));
            Assert.Equal<IEnumerable<string>>(new[] { "echt" }, await app.NamesAsync("/" + own));
        }
        finally
        {
            await app.DoneAsync("delete", new { paths = new[] { "/" + own } });
        }
    }
}
