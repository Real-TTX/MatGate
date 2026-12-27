using System.Text.Json.Nodes;
using Matgate.Files;
using Matgate.Models;
using Xunit;

namespace Matgate.Access.Tests;

// Moving, renaming and copying where the server behind is not perfect: whatever goes wrong, the original stays until the copy is known to be whole.
public sealed class AppFilesMoveTests : IAsyncLifetime
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "matgate-moves-" + Guid.NewGuid().ToString("N"));
    private readonly MatgateUser _anna = new() { UserName = "anna", IsAdmin = true };
    private readonly ServerEndpoint _nas = new() { Name = "NAS", Protocol = ServerProtocol.Sftp, Host = "nas", UserName = "demo", FileRootPath = "/" };
    private FolderGateway _gateway = null!;
    private AppFilesHost _host = null!;
    private string _token = "";

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_root);
        _gateway = new FolderGateway(_root);
        _host = await AppFilesHost.StartAsync(_gateway);
        await _host.Store.UpdateUsersAsync(users => users.Add(_anna));
        await _host.Store.UpdateServersAsync(servers => servers.Add(_nas));
        _token = _host.Token(_anna);
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
        Directory.Delete(_root, recursive: true);
    }

    private string OnDisk(string path) => Path.Combine([_root, .. path.Split('/')]);

    private void Put(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(OnDisk(path))!);
        File.WriteAllText(OnDisk(path), content);
        File.SetLastWriteTimeUtc(OnDisk(path), new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc));
    }

    private string[] Tree() =>
        [.. Directory.EnumerateFileSystemEntries(_root, "*", SearchOption.AllDirectories).Select(path => Path.GetRelativePath(_root, path).Replace('\\', '/')).Order(StringComparer.Ordinal)];

    private async Task<(int Status, string Error)> SendAsync(string action, object body, bool browser = false, CancellationToken cancellationToken = default)
    {
        using var request = browser
            ? AppFilesHost.Request(HttpMethod.Post, $"/api/files/{_nas.Id}/{action}", cookie: await _host.CookieAsync(_anna), csrf: AppFilesHost.Csrf, body: body)
            : AppFilesHost.Request(HttpMethod.Post, $"/app/api/files/{_nas.Id}/{action}", _token, body: body);
        using var response = await _host.Http.SendAsync(request, cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        return ((int)response.StatusCode, text.StartsWith('{') ? JsonNode.Parse(text)!["error"]?.GetValue<string>() ?? "" : text);
    }

    private static object Move(string path, string to) => new { paths = new[] { path }, destinationPath = to };

    public static TheoryData<string, bool> Ways => new() { { "move", false }, { "move", true }, { "rename", false }, { "rename", true } };

    private Task<(int Status, string Error)> TransferAsync(string action, bool browser) =>
        SendAsync(action, action == "move" ? Move("/Ordner", "/Ziel") : new { path = "/Ordner", name = "Neu" }, browser);

    [Theory]
    [MemberData(nameof(Ways))]
    public async Task A_file_read_only_partly_keeps_its_original(string action, bool browser)
    {
        Put("Ordner/a.txt", new string('x', 5000));
        Directory.CreateDirectory(OnDisk("Ziel"));
        var before = Tree();
        _gateway.BreakAfter = 1000; // The end comes early, and nobody says so.

        Assert.Equal(400, (await TransferAsync(action, browser)).Status);

        Assert.Equal(before, Tree());
        Assert.Equal(5000, File.ReadAllText(OnDisk("Ordner/a.txt")).Length);
    }

    [Theory]
    [MemberData(nameof(Ways))]
    public async Task A_file_written_only_partly_keeps_its_original(string action, bool browser)
    {
        Put("Ordner/a.txt", new string('x', 5000));
        Directory.CreateDirectory(OnDisk("Ziel"));
        var before = Tree();
        _gateway.KeepOnly = 1000;

        Assert.Equal(400, (await TransferAsync(action, browser)).Status);

        Assert.Equal(before, Tree());
        Assert.Equal(5000, File.ReadAllText(OnDisk("Ordner/a.txt")).Length);
    }

    [Theory]
    [MemberData(nameof(Ways))]
    public async Task A_folder_that_cannot_be_listed_for_a_moment_is_no_file(string action, bool browser)
    {
        Put("Ordner/innen/a.txt", "a");
        Directory.CreateDirectory(OnDisk("Ziel"));
        var before = Tree();
        _gateway.BeforeList = path => path == "/Ordner/innen" ? throw new RemoteFileException(RemoteFileFailure.Unreachable, "WebDAV: 503") : Task.CompletedTask;

        Assert.Equal(400, (await TransferAsync(action, browser)).Status);

        Assert.Equal(before, Tree());
    }

    [Theory]
    [InlineData("a.txt")]
    [InlineData("neu.txt")]
    public async Task What_changes_while_it_is_moved_keeps_its_original(string name)
    {
        Put("Ordner/a.txt", "alt");
        Put("Ordner/b.txt", "b");
        Directory.CreateDirectory(OnDisk("Ziel"));
        _gateway.BeforeUpload = path =>
        {
            if (path.EndsWith("/b.txt", StringComparison.Ordinal))
            {
                File.WriteAllText(OnDisk("Ordner/" + name), "neu");
            }

            return Task.CompletedTask;
        };

        Assert.Equal(400, (await TransferAsync("move", browser: false)).Status);

        Assert.Equal(("neu", "b"), (File.ReadAllText(OnDisk("Ordner/" + name)), File.ReadAllText(OnDisk("Ordner/b.txt"))));
        Assert.False(Directory.Exists(OnDisk("Ziel/Ordner")));
    }

    // The browser's file manager writes over a file of the same name - which may be the very same file by another way.
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task What_is_moved_onto_itself_through_a_link_stays(bool hidesTimes, bool canRename)
    {
        Put("Ordner/a.txt", "a");
        Put("Ordner/innen/b.txt", "b");
        _gateway.Links["/Link"] = "/Ordner";
        (_gateway.HidesTimes, _gateway.CanRename) = (hidesTimes, canRename);
        var before = Tree();

        Assert.Equal((200, ""), await SendAsync("move", Move("/Ordner/a.txt", "/Link"), browser: true));
        Assert.Equal((200, ""), await SendAsync("move", Move("/Ordner/innen", "/Link"), browser: true));

        Assert.Equal(before, Tree());
        Assert.Equal(("a", "b"), (File.ReadAllText(OnDisk("Ordner/a.txt")), File.ReadAllText(OnDisk("Ordner/innen/b.txt"))));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_file_that_only_looks_like_the_one_it_replaces_replaces_it(bool canRename)
    {
        _gateway.CanRename = canRename;
        Put("a.txt", "neu");
        Put("Ziel/a.txt", "alt"); // As long, of the same time.

        Assert.Equal((200, ""), await SendAsync("move", Move("/a.txt", "/Ziel"), browser: true));

        Assert.Equal(["Ziel", "Ziel/a.txt"], Tree());
        Assert.Equal("neu", File.ReadAllText(OnDisk("Ziel/a.txt")));
    }

    // The server moves it after all while it is copied (a proxy answered "502" for it), or somebody else takes the original away: the copy is all there is.
    [Fact]
    public async Task A_copy_whose_original_is_gone_stays()
    {
        Put("Ordner/a.txt", "a");
        Put("Ordner/b.txt", "b");
        Directory.CreateDirectory(OnDisk("Ziel"));
        var uploads = 0;
        _gateway.BeforeUpload = _ =>
        {
            if (++uploads == 2)
            {
                Directory.Delete(OnDisk("Ordner"), recursive: true);
            }

            return Task.CompletedTask;
        };

        await TransferAsync("move", browser: false);

        Assert.Equal(["Ziel", "Ziel/Ordner", "Ziel/Ordner/a.txt", "Ziel/Ordner/b.txt"], Tree());
    }

    [Fact]
    public async Task The_browser_still_replaces_a_file_and_an_app_does_not()
    {
        _gateway.CanRename = true;
        Put("a.txt", "neu");
        Put("Ziel/a.txt", "alt");

        Assert.Equal(409, (await SendAsync("move", Move("/a.txt", "/Ziel"))).Status);
        Assert.Equal("alt", File.ReadAllText(OnDisk("Ziel/a.txt")));
        Assert.Equal((200, ""), await SendAsync("move", Move("/a.txt", "/Ziel"), browser: true));
        Assert.Equal("neu", File.ReadAllText(OnDisk("Ziel/a.txt")));
        Assert.False(File.Exists(OnDisk("a.txt")));
    }

    [Theory]
    [MemberData(nameof(Ways))]
    public async Task A_server_that_can_rename_copies_nothing(string action, bool browser)
    {
        _gateway.CanRename = true;
        _gateway.BeforeUpload = path => throw new InvalidOperationException("written: " + path);
        Put("Ordner/a.txt", "a");
        Directory.CreateDirectory(OnDisk("Ziel"));

        Assert.Equal((200, ""), await TransferAsync(action, browser));

        Assert.Equal(action == "move" ? ["Ziel", "Ziel/Ordner", "Ziel/Ordner/a.txt"] : ["Neu", "Neu/a.txt", "Ziel"], Tree());
    }

    // "up" leads to the folder everything lies in: followed, the copy would find itself again and again.
    [Theory]
    [InlineData("copy")]
    [InlineData("move")]
    public async Task A_link_to_a_folder_is_not_followed(string action)
    {
        Put("Ordner/a.txt", "a");
        Directory.CreateDirectory(OnDisk("Ziel"));
        _gateway.Links["/Ordner/up"] = "/";
        var before = Tree();

        var (status, error) = await SendAsync(action, Move("/Ordner", "/Ziel"));

        Assert.Equal(400, status);
        Assert.Contains("up", error);
        Assert.Equal(before, Tree());
    }

    [Fact]
    public async Task A_link_to_a_file_is_copied_as_the_file_and_a_download_ends()
    {
        Put("Ordner/a.txt", "a");
        Directory.CreateDirectory(OnDisk("Ziel"));
        _gateway.Links["/Ordner/Link.txt"] = "/Ordner/a.txt";
        Assert.Equal(200, (await SendAsync("copy", Move("/Ordner", "/Ziel"))).Status);
        Assert.Equal("a", File.ReadAllText(OnDisk("Ziel/Ordner/Link.txt")));

        // As a ZIP the links are followed - but not for ever.
        _gateway.Links["/Ordner/up"] = "/Ordner";
        using var response = await _host.Http.SendAsync(AppFilesHost.Request(
            HttpMethod.Get, $"/api/files/{_nas.Id}/download-selection?path=/Ordner&name=x.zip", cookie: await _host.CookieAsync(_anna)));
        Assert.Equal(400, (int)response.StatusCode);
    }

    [Fact]
    public async Task Other_capitals_that_fail_halfway_say_where_the_content_is()
    {
        Put("video.mp4", "film");
        _gateway.BeforeUpload = path => path.EndsWith("Video.mp4", StringComparison.Ordinal) ? throw new IOException("disk full") : Task.CompletedTask;

        var (status, error) = await SendAsync("rename", new { path = "/video.mp4", name = "Video.mp4" });

        Assert.Equal(400, status);
        var left = Assert.Single(Tree());
        Assert.StartsWith("Video.mp4.matgate-", left);
        Assert.Contains(left, error);
        Assert.Equal("film", File.ReadAllText(OnDisk(left)));
    }

    [Fact]
    public async Task Other_capitals_that_fail_at_once_leave_nothing_behind()
    {
        Put("video.mp4", "film");
        _gateway.KeepOnly = 2;

        Assert.Equal(400, (await SendAsync("rename", new { path = "/video.mp4", name = "Video.mp4" })).Status);

        Assert.Equal(["video.mp4"], Tree());
        Assert.Equal("film", File.ReadAllText(OnDisk("video.mp4")));
    }

    [Fact]
    public async Task Other_capitals_are_finished_when_the_app_hangs_up_halfway()
    {
        Put("video.mp4", "film");
        using var app = new CancellationTokenSource();
        _gateway.BeforeUpload = async path =>
        {
            if (path.EndsWith("Video.mp4", StringComparison.Ordinal))
            {
                await app.CancelAsync();
                await Task.Delay(700); // The server notices.
            }
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SendAsync("rename", new { path = "/video.mp4", name = "Video.mp4" }, cancellationToken: app.Token));

        for (var wait = 0; wait < 100 && !Tree().SequenceEqual(["Video.mp4"]); wait++)
        {
            await Task.Delay(100);
        }

        Assert.Equal(["Video.mp4"], Tree());
        Assert.Equal("film", File.ReadAllText(OnDisk("Video.mp4")));
    }
}
