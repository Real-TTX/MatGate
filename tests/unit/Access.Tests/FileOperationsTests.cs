using System.Net;
using System.Net.Sockets;
using System.Text;
using Matgate.Files;
using Matgate.Models;
using Matgate.Services;
using Xunit;

namespace Matgate.Access.Tests;

// What a client app does with the file connections (FileOperations), a sparse FTP server, and MatGate's own areas.
public sealed class FileOperationsTests
{
    // A place that does not tell capitals apart, as most Windows shares.
    private sealed class Share : IFileStore
    {
        public SortedDictionary<string, string> Files { get; } = new(StringComparer.OrdinalIgnoreCase);

        public bool CanRename { get; set; }

        public bool IsEndKnown { get; set; } = true;

        public Task<FileGatewayListResult> ListAsync(string? path, CancellationToken cancellationToken)
        {
            var folder = RemoteFiles.NormalizeVirtualPath(path);
            return Task.FromResult(new FileGatewayListResult(folder, "/", [.. Files.Keys.Where(file => RemoteFiles.ParentVirtualPath(file) == folder)
                .Select(file => new FileGatewayEntry(RemoteFiles.FileNameFromPath(file), file, false, null, null))]));
        }

        public Task<FileGatewayDownload> DownloadAsync(string path, CancellationToken cancellationToken) =>
            Task.FromResult(new FileGatewayDownload(new MemoryStream(Encoding.UTF8.GetBytes(Files[path])), path, "") { IsEndKnown = IsEndKnown });

        public async Task UploadAsync(string folder, Stream content, string fileName, CancellationToken cancellationToken) =>
            Files[RemoteFiles.CombineVirtualPath(folder, fileName)] = await new StreamReader(content).ReadToEndAsync(cancellationToken);

        public Task CreateDirectoryAsync(string folder, string name, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task DeleteAsync(string path, CancellationToken cancellationToken) => Task.FromResult(Files.Remove(path));

        public Task<bool> RenameAsync(string path, string newPath, CancellationToken cancellationToken)
        {
            if (CanRename)
            {
                if (!string.Equals(path, newPath, StringComparison.OrdinalIgnoreCase) && Files.ContainsKey(newPath))
                {
                    throw new RemoteFileException(RemoteFileFailure.Exists, "exists");
                }

                Files.Remove(path, out var content);
                Files[newPath] = content!;
            }

            return Task.FromResult(CanRename);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Other_capitals_never_lose_the_file(bool canRename)
    {
        var share = new Share { CanRename = canRename, Files = { ["/video.mp4"] = "film" } };

        var error = await Record.ExceptionAsync(() => FileOperations.RenameAsync(share, "/video.mp4", "Video.mp4"));

        Assert.Equal(canRename, error is null);
        Assert.Equal([new(canRename ? "/Video.mp4" : "/video.mp4", "film")], share.Files);
    }

    [Fact]
    public async Task A_move_is_the_places_own_and_replaces_nothing()
    {
        var share = new Share { CanRename = true, IsEndKnown = false, Files = { ["/a.txt"] = "a", ["/b.txt"] = "b" } };
        Assert.Empty((await FileOperations.MoveAsync(share, ["/a.txt"], share, "/Ziel", sameStore: true)).Failed);
        Assert.Equal("a", share.Files["/Ziel/a.txt"]);

        share.IsEndKnown = true;
        share.Files["/a.txt"] = "neu";
        Assert.Empty((await FileOperations.MoveAsync(share, ["/a.txt"], share, "/Ziel", sameStore: true)).Failed);
        Assert.Equal([new("/b.txt", "b"), new("/Ziel/a (2).txt", "neu"), new("/Ziel/a.txt", "a")], share.Files);
    }

    [Fact]
    public async Task An_original_stays_when_the_end_of_its_file_is_not_certain()
    {
        var share = new Share { IsEndKnown = false, Files = { ["/a.txt"] = "a" } };

        Assert.Single((await FileOperations.MoveAsync(share, ["/a.txt"], share, "/Ziel", sameStore: true)).Failed);
        await Assert.ThrowsAsync<IOException>(() => FileOperations.RenameAsync(share, "/a.txt", "b.txt"));

        Assert.Equal([new("/a.txt", "a")], share.Files);
    }

    [Theory]
    [InlineData("shows")]
    [InlineData("refuses")]
    [InlineData("nothing")]
    public async Task Ftp_lists_names_with_a_dot_and_works_with_servers_that_do_not_know_how(string all)
    {
        using var stop = new CancellationTokenSource();
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        _ = ServeFtpAsync(listener, all, stop.Token);
        var target = new FileTarget { Protocol = FileProtocol.Ftp, Host = "127.0.0.1", Port = ((IPEndPoint)listener.LocalEndpoint).Port, UserName = "demo", FileRootPath = "/" };

        var names = (await RemoteFiles.ListAsync(target, "/")).Entries.Select(entry => entry.Name).Order(StringComparer.Ordinal);

        await stop.CancelAsync();
        listener.Stop();
        Assert.Equal(all == "shows" ? [".htaccess", "index.html"] : ["index.html"], names);
    }

    // As little of FTP as a listing takes, without MLSD.
    private static async Task ServeFtpAsync(TcpListener listener, string all, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            using var client = await listener.AcceptTcpClientAsync(cancellationToken);
            using var reader = new StreamReader(client.GetStream(), Encoding.ASCII);
            await using var writer = new StreamWriter(client.GetStream(), Encoding.ASCII) { NewLine = "\r\n", AutoFlush = true };
            using var data = new TcpListener(IPAddress.Loopback, 0);
            data.Start();
            var port = ((IPEndPoint)data.LocalEndpoint).Port;
            await writer.WriteLineAsync("220 Hello");
            while (await reader.ReadLineAsync(cancellationToken) is { } line)
            {
                switch (line.Split(' ')[0].ToUpperInvariant())
                {
                    case "USER":
                        await writer.WriteLineAsync("331 Password");
                        break;
                    case "PASS":
                        await writer.WriteLineAsync("230 In");
                        break;
                    case "TYPE":
                    case "CWD":
                        await writer.WriteLineAsync("200 OK");
                        break;
                    case "PWD":
                        await writer.WriteLineAsync("257 \"/\"");
                        break;
                    case "EPSV":
                        await writer.WriteLineAsync($"229 Extended (|||{port}|)");
                        break;
                    case "PASV":
                        await writer.WriteLineAsync($"227 Passive (127,0,0,1,{port / 256},{port % 256})");
                        break;
                    case "LIST" when line.Contains("-a") && all == "refuses":
                        (await data.AcceptTcpClientAsync(cancellationToken)).Dispose();
                        await writer.WriteLineAsync("501 Invalid number of arguments");
                        break;
                    case "LIST":
                        await writer.WriteLineAsync("150 Here it comes");
                        using (var transfer = await data.AcceptTcpClientAsync(cancellationToken))
                        {
                            var hidden = line.Contains("-a");
                            var text = (hidden && all == "nothing" ? "" : "-rw-r--r-- 1 demo demo 4 Jan 02 2026 index.html\r\n")
                                + (hidden && all == "shows" ? "-rw-r--r-- 1 demo demo 4 Jan 02 2026 .htaccess\r\n" : "");
                            await transfer.GetStream().WriteAsync(Encoding.ASCII.GetBytes(text), cancellationToken);
                        }

                        await writer.WriteLineAsync("226 Done");
                        break;
                    case "QUIT":
                        await writer.WriteLineAsync("221 Bye");
                        break;
                    default:
                        await writer.WriteLineAsync("502 Not here");
                        break;
                }
            }
        }
    }

    // /dev/shm is a disk of its own in /dev: a folder cannot be renamed to there, and copying is the way. Only on Linux as root (a container).
    [Fact]
    public async Task An_area_with_another_disk_in_it_says_that_it_cannot_rename_there()
    {
        if (!OperatingSystem.IsLinux() || !Directory.Exists("/dev/shm") || Environment.UserName != "root")
        {
            return;
        }

        var name = "matgate-disk-" + Guid.NewGuid().ToString("N");
        var folder = Directory.CreateDirectory("/dev/" + name).FullName;
        try
        {
            var area = new ServerEndpoint { Name = "Ablage", Protocol = ServerProtocol.Local, FileRootPath = "/dev" };
            Assert.False(await new FileGatewayService(null!).RenameAsync(area, "/" + name, "/shm/" + name));
            Assert.True(Directory.Exists(folder));
        }
        finally
        {
            Directory.Delete(folder);
        }
    }
}
