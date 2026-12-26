using Matgate.Files;
using Matgate.Models;
using Matgate.Services;
using Renci.SshNet.Common;

namespace Matgate.Access.Tests;

// A "server" that is a folder on this disk, behind the gateway's interface: FileRootPath lies in it as on a real one, and what is missing is said
// the way SFTP says it - with an exception that is no InvalidOperationException.
internal sealed class FolderGateway(string root) : IFileGatewayService
{
    // Thrown by every call when set: a server that cannot be reached, a password it refuses.
    public Exception? Failure { get; set; }

    // The bytes a download gives before it breaks off.
    public int? BreakAfter { get; set; }

    public string OnDisk(ServerEndpoint server, string? path)
    {
        if (Failure is not null)
        {
            throw Failure;
        }

        return Path.GetFullPath(Path.Combine(root, RemoteFiles.ToRemotePosixPath(server.FileRootPath, RemoteFiles.NormalizeVirtualPath(path)).TrimStart('/')));
    }

    public Task<FileGatewayListResult> ListAsync(ServerEndpoint server, string? path, CancellationToken cancellationToken = default)
    {
        var folder = OnDisk(server, path);
        var place = RemoteFiles.NormalizeVirtualPath(path);
        if (!Directory.Exists(folder))
        {
            throw new SftpPathNotFoundException("No such file");
        }

        var entries = new DirectoryInfo(folder).EnumerateFileSystemInfos()
            .Select(entry => new FileGatewayEntry(entry.Name, RemoteFiles.CombineVirtualPath(place, entry.Name), entry is DirectoryInfo, (entry as FileInfo)?.Length, entry.LastWriteTimeUtc))
            .ToList();
        return Task.FromResult(new FileGatewayListResult(place, RemoteFiles.ParentVirtualPath(place), entries));
    }

    public Task<FileGatewayDownload> DownloadAsync(ServerEndpoint server, string? path, CancellationToken cancellationToken = default)
    {
        var file = Existing(server, path);
        return Task.FromResult(new FileGatewayDownload(File.OpenRead(file), Path.GetFileName(file), RemoteFiles.ContentTypeFromPath(file)));
    }

    public Task<string> GetSftpHomeDirectoryAsync(ServerEndpoint server, CancellationToken cancellationToken = default) => Task.FromResult("/");

    public Task<FileGatewayFileInfo> GetFileInfoAsync(ServerEndpoint server, string? path, CancellationToken cancellationToken = default)
    {
        var file = Existing(server, path);
        return Task.FromResult(new FileGatewayFileInfo(Path.GetFileName(file), RemoteFiles.ContentTypeFromPath(file), new FileInfo(file).Length));
    }

    public async Task CopyRangeAsync(ServerEndpoint server, string? path, Stream output, long offset, long length, CancellationToken cancellationToken = default)
    {
        await using var input = File.OpenRead(Existing(server, path));
        input.Position = offset;
        await RemoteFiles.CopyExactlyAsync(input, output, BreakAfter ?? length, cancellationToken);
    }

    public async Task UploadAsync(ServerEndpoint server, string? path, Stream content, string fileName, CancellationToken cancellationToken = default)
    {
        await using var output = File.Create(OnDisk(server, RemoteFiles.CombineVirtualPath(path ?? "/", fileName)));
        await content.CopyToAsync(output, cancellationToken);
    }

    public Task CreateFileAsync(ServerEndpoint server, string? path, string fileName, CancellationToken cancellationToken = default) =>
        UploadAsync(server, path, Stream.Null, fileName, cancellationToken);

    public Task CreateDirectoryAsync(ServerEndpoint server, string? path, string directoryName, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(OnDisk(server, RemoteFiles.CombineVirtualPath(path ?? "/", directoryName)));
        return Task.CompletedTask;
    }

    public Task DeleteAsync(ServerEndpoint server, string? path, CancellationToken cancellationToken = default)
    {
        var entry = OnDisk(server, path);
        if (Directory.Exists(entry))
        {
            Directory.Delete(entry, recursive: true);
        }
        else
        {
            File.Delete(Existing(server, path));
        }

        return Task.CompletedTask;
    }

    private string Existing(ServerEndpoint server, string? path)
    {
        var file = OnDisk(server, path);
        return File.Exists(file) ? file : throw new SftpPathNotFoundException("No such file");
    }
}
