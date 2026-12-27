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

    // Whether the server has a rename of its own; without, a move is a copy and a deletion.
    public bool CanRename { get; set; }

    // The listing says nothing about when a file was changed.
    public bool HidesTimes { get; set; }

    // Symbolic links: their path, and the path they lead to.
    public Dictionary<string, string> Links { get; } = new(StringComparer.Ordinal);

    // Called with the path before a folder is listed or a file is written: to throw, or to do something in between.
    public Func<string, Task>? BeforeList { get; set; }

    public Func<string, Task>? BeforeUpload { get; set; }

    // The bytes of an upload that are kept, without a word about the rest.
    public int? KeepOnly { get; set; }

    public string OnDisk(ServerEndpoint server, string? path)
    {
        if (Failure is not null)
        {
            throw Failure;
        }

        return Path.GetFullPath(Path.Combine(root, RemoteFiles.ToRemotePosixPath(server.FileRootPath, Followed(path)).TrimStart('/')));
    }

    private string Followed(string? path)
    {
        var place = RemoteFiles.NormalizeVirtualPath(path);
        while (Links.FirstOrDefault(link => (place + "/").StartsWith(link.Key + "/", StringComparison.Ordinal)) is { Key: not null } followed)
        {
            place = RemoteFiles.NormalizeVirtualPath(followed.Value + place[followed.Key.Length..]);
        }

        return place;
    }

    public async Task<FileGatewayListResult> ListAsync(ServerEndpoint server, string? path, CancellationToken cancellationToken = default)
    {
        var folder = OnDisk(server, path);
        var place = RemoteFiles.NormalizeVirtualPath(path);
        await (BeforeList?.Invoke(place) ?? Task.CompletedTask);
        if (!Directory.Exists(folder))
        {
            throw new SftpPathNotFoundException("No such file");
        }

        var entries = new DirectoryInfo(folder).EnumerateFileSystemInfos()
            .Select(entry => new FileGatewayEntry(entry.Name, RemoteFiles.CombineVirtualPath(place, entry.Name), entry is DirectoryInfo, (entry as FileInfo)?.Length, HidesTimes ? null : entry.LastWriteTimeUtc))
            .Concat(Links.Keys.Where(link => RemoteFiles.ParentVirtualPath(link) == Followed(place)).Select(RemoteFiles.FileNameFromPath)
                .Select(name => new FileGatewayEntry(name, RemoteFiles.CombineVirtualPath(place, name), false, 7, null) { IsLink = true }))
            .ToList();
        return new FileGatewayListResult(place, RemoteFiles.ParentVirtualPath(place), entries);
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
        var place = RemoteFiles.CombineVirtualPath(path ?? "/", fileName);
        await (BeforeUpload?.Invoke(place) ?? Task.CompletedTask);
        await using var output = File.Create(OnDisk(server, place));
        if (KeepOnly is { } count)
        {
            await RemoteFiles.CopyExactlyAsync(content, output, count, cancellationToken);
            return;
        }

        await content.CopyToAsync(output, cancellationToken);
    }

    public Task<bool> RenameAsync(ServerEndpoint server, string? path, string? newPath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!CanRename)
        {
            return Task.FromResult(false);
        }

        var (source, target) = (OnDisk(server, path), OnDisk(server, newPath));
        if (Links.Remove(path!, out var leadsTo))
        {
            Links[newPath!] = leadsTo;
        }
        else if ((source == target || !string.Equals(source, target, StringComparison.OrdinalIgnoreCase)) && (File.Exists(target) || Directory.Exists(target)))
        {
            throw new RemoteFileException(RemoteFileFailure.Exists, "exists");
        }
        else
        {
            Directory.Move(source, target);
        }

        return Task.FromResult(true);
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
        if (Links.Remove(RemoteFiles.NormalizeVirtualPath(path)))
        {
            return Task.CompletedTask;
        }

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
