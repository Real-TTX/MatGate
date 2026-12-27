using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;
using Matgate.Files;
using Matgate.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Matgate.Access.Tests;

// MatGate's WebDAV client: how it reads a server's answers (the same on every system), and the way of an app through MatGate against a server in
// memory that answers as sparsely as some do.
public sealed class WebDavTests
{
    [Theory]
    [InlineData("/dav/My%20File.txt", "/dav/My File.txt")]
    [InlineData("/dav/%C3%9Cbersicht.txt", "/dav/Übersicht.txt")]
    [InlineData("/dav/100%2525.txt", "/dav/100%25.txt")]
    [InlineData("/dav/%2541.txt", "/dav/%41.txt")]
    [InlineData("/dav/a%2Bb+c%23%3F.txt", "/dav/a+b+c#?.txt")]
    [InlineData("/dav/Mein%20Ordner/", "/dav/Mein Ordner")]
    [InlineData("/dav/roh Ü.txt", "/dav/roh Ü.txt")]
    [InlineData("https://cloud.example:8443/dav/My%20File.txt", "/dav/My File.txt")]
    [InlineData("HTTP://cloud.example/dav/100%2525.txt", "/dav/100%25.txt")]
    [InlineData("https://cloud.example/dav/%C3%9Cbersicht/", "/dav/Übersicht")]
    [InlineData("https://cloud.example", "")]
    [InlineData("/", "")]
    public void A_name_in_an_answer_is_decoded_once_on_every_system(string href, string path) => Assert.Equal(path, RemoteFiles.WebDavHrefPath(href));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void No_client_has_a_time_for_the_whole_request(bool relaxed)
    {
        using var client = RemoteFiles.NewWebDavClient(relaxed);
        Assert.Equal(Timeout.InfiniteTimeSpan, client.Timeout);
    }

    // The server in memory: "/dav/…" decoded to its content, null for a folder.
    private sealed class Server : IAsyncDisposable
    {
        private readonly WebApplication _app;

        public Server()
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Test" });
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Logging.ClearProviders();
            _app = builder.Build();
            _app.Run(AnswerAsync);
        }

        public ConcurrentDictionary<string, byte[]?> Items { get; } = new() { ["/dav"] = null };

        public ConcurrentQueue<string> Requests { get; } = new();

        public ConcurrentQueue<string> Cookies { get; } = new();

        public bool CanMove { get; set; }

        public bool SaysLengths { get; set; }

        // Cuts the connection in the middle of a file.
        public bool Breaks { get; set; }

        public Func<string, int?>? Status { get; set; }

        public TimeSpan BeforeAnswer { get; set; }

        public string Address => _app.Urls.First();

        public Task StartAsync() => _app.StartAsync();

        private static string Decoded(string target) => Uri.UnescapeDataString(new Uri(new Uri("http://x"), target).AbsolutePath).TrimEnd('/');

        private async Task AnswerAsync(HttpContext context)
        {
            var path = Uri.UnescapeDataString(context.Features.Get<IHttpRequestFeature>()!.RawTarget).TrimEnd('/');
            var method = context.Request.Method;
            Requests.Enqueue(method + " " + path);
            Cookies.Enqueue(context.Request.Headers.Cookie.ToString());
            context.Response.Headers.SetCookie = "session=anna; Path=/";
            if (Status?.Invoke(method + " " + path) is { } status)
            {
                context.Response.StatusCode = status;
                return;
            }

            if (method == "PUT")
            {
                using var body = new MemoryStream();
                await context.Request.Body.CopyToAsync(body);
                Items[path] = body.ToArray();
                context.Response.StatusCode = 201;
                return;
            }

            await Task.Delay(BeforeAnswer);
            if (method == "MKCOL")
            {
                context.Response.StatusCode = Items.TryAdd(path, null) ? 201 : 405;
                return;
            }

            if (!Items.TryGetValue(path, out var content))
            {
                context.Response.StatusCode = 404;
                return;
            }

            switch (method)
            {
                case "PROPFIND":
                    await ListAsync(context, path);
                    break;
                case "HEAD":
                    context.Response.ContentLength = SaysLengths ? content?.Length : null;
                    break;
                case "GET" when Breaks:
                    await context.Response.Body.WriteAsync(content!.AsMemory(0, content!.Length / 2));
                    await context.Response.Body.FlushAsync();
                    context.Abort();
                    break;
                case "GET":
                    await context.Response.Body.WriteAsync(content!);
                    break;
                case "DELETE":
                    foreach (var key in Under(path))
                    {
                        Items.TryRemove(key, out _);
                    }

                    break;
                case "MOVE" when CanMove:
                    Assert.Equal("F", context.Request.Headers["Overwrite"]);
                    var target = Decoded(context.Request.Headers["Destination"].ToString());
                    if (Items.ContainsKey(target))
                    {
                        context.Response.StatusCode = 412;
                        break;
                    }

                    foreach (var key in Under(path))
                    {
                        Items.TryRemove(key, out var item);
                        Items[target + key[path.Length..]] = item;
                    }

                    context.Response.StatusCode = 201;
                    break;
                default:
                    context.Response.StatusCode = 405;
                    break;
            }
        }

        private string[] Under(string path) => [.. Items.Keys.Where(key => (key + "/").StartsWith(path + "/", StringComparison.Ordinal))];

        private async Task ListAsync(HttpContext context, string path)
        {
            var text = new StringBuilder("<?xml version=\"1.0\"?><D:multistatus xmlns:D=\"DAV:\">");
            foreach (var (key, content) in Items.Where(item => item.Key == path || item.Key.LastIndexOf('/') == path.Length && item.Key.StartsWith(path, StringComparison.Ordinal)))
            {
                var href = string.Join('/', key.Split('/').Select(Uri.EscapeDataString)) + (content is null ? "/" : "");
                text.Append($"<D:response><D:href>{href}</D:href><D:propstat><D:prop><D:resourcetype>{(content is null ? "<D:collection/>" : "")}</D:resourcetype>");
                text.Append(SaysLengths && content is not null ? $"<D:getcontentlength>{content.Length}</D:getcontentlength>" : "");
                text.Append("</D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat></D:response>");
            }

            context.Response.StatusCode = 207;
            await context.Response.WriteAsync(text.Append("</D:multistatus>").ToString());
        }

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }

    private sealed class Session(AppFilesHost host, string token, Guid server) : IAsyncDisposable
    {
        public static async Task<Session> OpenAsync(Server dav, string root = "dav")
        {
            await dav.StartAsync();
            var host = await AppFilesHost.StartAsync();
            var user = new MatgateUser { UserName = "anna", IsAdmin = true };
            var server = new ServerEndpoint { Name = "Cloud", Protocol = ServerProtocol.WebDav, Host = dav.Address, Port = new Uri(dav.Address).Port, UserName = "demo", FileRootPath = root };
            await host.Store.UpdateUsersAsync(users => users.Add(user));
            await host.Store.UpdateServersAsync(servers => servers.Add(server));
            return new Session(host, host.Token(user), server.Id);
        }

        public async Task<(int Status, JsonNode? Body)> SendAsync(HttpMethod method, string rest, object? body = null)
        {
            using var request = AppFilesHost.Request(method, $"/app/api/files/{server}/{rest}", token, body: body);
            using var response = await host.Http.SendAsync(request);
            var text = await response.Content.ReadAsStringAsync();
            return ((int)response.StatusCode, text.StartsWith('{') ? JsonNode.Parse(text) : null);
        }

        public async Task<int> PostAsync(string action, object body) => (await SendAsync(HttpMethod.Post, action, body)).Status;

        public async Task<string[]> NamesAsync(string path) =>
            [.. (await SendAsync(HttpMethod.Get, "list?path=" + Uri.EscapeDataString(path))).Body!["entries"]!.AsArray().Select(entry => entry!["name"]!.GetValue<string>()).Order(StringComparer.Ordinal)];

        public ValueTask DisposeAsync() => host.DisposeAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Names_survive_a_server_that_answers_with_paths(bool canMove)
    {
        await using var dav = new Server { CanMove = canMove };
        dav.Items["/dav/Mein Ordner"] = null;
        dav.Items["/dav/Mein Ordner/Übersicht 100%25.txt"] = "x"u8.ToArray();
        await using var app = await Session.OpenAsync(dav, "dav/Mein Ordner");

        Assert.Equal(["Übersicht 100%25.txt"], await app.NamesAsync("/"));
        Assert.Equal(409, await app.PostAsync("upload", AppFilesHost.Upload("/", "Übersicht 100%25.txt", "neu"u8.ToArray())));
        Assert.Equal(200, await app.PostAsync("mkdir", new { path = "/", name = "Ä b" }));
        Assert.Equal(200, await app.PostAsync("move", new { paths = new[] { "/Übersicht 100%25.txt" }, destinationPath = "/Ä b" }));
        Assert.Equal(["Übersicht 100%25.txt"], await app.NamesAsync("/Ä b"));
        Assert.Equal(["Ä b"], await app.NamesAsync("/"));
        Assert.Equal(200, await app.PostAsync("rename", new { path = "/Ä b", name = "ä B" }));
        Assert.Equal("x"u8.ToArray(), dav.Items["/dav/Mein Ordner/ä B/Übersicht 100%25.txt"]);
        Assert.Equal(canMove, !dav.Requests.Any(request => request.StartsWith("PUT", StringComparison.Ordinal)));
    }

    // The client is one for everybody: the session of one account must not go along with another's request.
    [Fact]
    public async Task A_servers_cookie_is_not_kept()
    {
        await using var dav = new Server();
        await using var app = await Session.OpenAsync(dav);

        await app.NamesAsync("/");
        await app.NamesAsync("/");

        Assert.Equal(2, dav.Cookies.Count);
        Assert.All(dav.Cookies, Assert.Empty);
    }

    // Neither HEAD nor the listing says how long a file is: that is no empty file.
    [Theory]
    [InlineData("rename")]
    [InlineData("move")]
    [InlineData("copy")]
    public async Task A_file_without_a_length_is_not_an_empty_one(string action)
    {
        await using var dav = new Server();
        dav.Items["/dav/a.txt"] = "inhalt"u8.ToArray();
        dav.Items["/dav/Ziel"] = null;
        await using var app = await Session.OpenAsync(dav);

        Assert.Equal(200, await app.PostAsync(action, action == "rename" ? new { path = "/a.txt", name = "b.txt" } : new { paths = new[] { "/a.txt" }, destinationPath = "/Ziel" }));

        Assert.Equal("inhalt"u8.ToArray(), dav.Items[action == "rename" ? "/dav/b.txt" : "/dav/Ziel/a.txt"]);
        Assert.Equal(action == "copy", dav.Items.ContainsKey("/dav/a.txt"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_file_that_breaks_off_keeps_its_original(bool saysLengths)
    {
        await using var dav = new Server { SaysLengths = saysLengths, Breaks = true };
        dav.Items["/dav/a.txt"] = new byte[100_000];
        await using var app = await Session.OpenAsync(dav);

        Assert.Equal(400, await app.PostAsync("rename", new { path = "/a.txt", name = "b.txt" }));

        Assert.Equal(100_000, dav.Items["/dav/a.txt"]!.Length);
        Assert.False(dav.Items.ContainsKey("/dav/b.txt"));
    }

    // MOVE that is refused, and a folder that cannot be listed just then: a HEAD on it would work, and make a file of it.
    [Theory]
    [InlineData(429)]
    [InlineData(503)]
    public async Task A_folder_a_busy_server_does_not_list_stays(int status)
    {
        await using var dav = new Server();
        dav.Items["/dav/Ordner"] = null;
        dav.Items["/dav/Ordner/a.txt"] = "a"u8.ToArray();
        dav.Status = request => request == "PROPFIND /dav/Ordner" ? status : null;
        await using var app = await Session.OpenAsync(dav);

        Assert.Equal(400, await app.PostAsync("rename", new { path = "/Ordner", name = "Neu" }));

        Assert.Equal(["/dav", "/dav/Ordner", "/dav/Ordner/a.txt"], dav.Items.Keys.Order(StringComparer.Ordinal));
    }

    // 207: a part of a folder could not be moved. It is no success, and copying the rest would not be one either.
    [Theory]
    [InlineData(207)]
    [InlineData(504)]
    public async Task A_move_that_may_have_happened_in_part_is_not_copied(int status)
    {
        await using var dav = new Server { Status = request => request.StartsWith("MOVE", StringComparison.Ordinal) ? status : null };
        dav.Items["/dav/a.txt"] = "a"u8.ToArray();
        await using var app = await Session.OpenAsync(dav);

        Assert.Equal(400, await app.PostAsync("rename", new { path = "/a.txt", name = "b.txt" }));

        Assert.DoesNotContain(dav.Requests, request => request.StartsWith("PUT", StringComparison.Ordinal) || request.StartsWith("DELETE", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_upload_may_take_as_long_as_something_moves_and_a_silent_server_does_not()
    {
        await using var dav = new Server();
        await using var app = await Session.OpenAsync(dav);
        var before = RemoteFiles.Patience;
        RemoteFiles.Patience = new WebDavPatience(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));
        try
        {
            // Slow at its source: how much a system takes into its buffers at once does not matter then.
            var target = new FileTarget { Protocol = FileProtocol.WebDav, Host = dav.Address, UserName = "demo", FileRootPath = "dav" };
            await RemoteFiles.UploadAsync(target, "/", new SlowStream(20, TimeSpan.FromMilliseconds(250)), "film.mp4");
            Assert.Equal(20_000, dav.Items["/dav/film.mp4"]!.Length);
            await Assert.ThrowsAsync<TimeoutException>(() => RemoteFiles.UploadAsync(target, "/", new SlowStream(2, TimeSpan.FromSeconds(5)), "steht.mp4"));

            dav.BeforeAnswer = TimeSpan.FromSeconds(6);
            var (status, body) = await app.SendAsync(HttpMethod.Get, "list");
            Assert.Equal((400, "unreachable"), (status, body!["code"]!.GetValue<string>()));
        }
        finally
        {
            RemoteFiles.Patience = before;
        }
    }

    // So many times a thousand bytes, each after a while.
    private sealed class SlowStream(int pieces, TimeSpan pause) : MemoryStream(new byte[pieces * 1000])
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(pause, cancellationToken);
            return Read(buffer.Span[..Math.Min(1000, buffer.Length)]);
        }
    }

    [Fact]
    public void Only_an_upload_is_measured_by_what_moves()
    {
        Assert.Equal(TimeSpan.FromSeconds(100), WebDavPatience.Default.For(HttpMethod.Get));
        Assert.True(WebDavPatience.Default.For(HttpMethod.Put) > TimeSpan.FromSeconds(100));
        Assert.True(WebDavPatience.Default.For(new HttpMethod("MOVE")) > TimeSpan.FromSeconds(100));
    }
}
