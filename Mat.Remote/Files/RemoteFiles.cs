using FluentFTP;
using Matgate.Models;
using Matgate.Services;
using Renci.SshNet;
using System.Net.Sockets;
using System.Text;
using System.Xml.Linq;
using System.Buffers;
using SMBLibrary;
using SMBLibrary.Client;
using SmbFileAttributes = SMBLibrary.FileAttributes;

namespace Matgate.Files;

// The file connections of Matgate and ThixGate (SFTP, FTP, SMB, WebDAV): one implementation for both ("Matgate first").
// Paths are virtual ("/" is the connection's root, FileRootPath on the target); every call opens its own connection.
// Matgate's FileGatewayService adds its own areas (local folders, agents) and the read-only check in front of it.
public static partial class RemoteFiles
{
    private const int SmbChunkSize = 1024 * 1024;

    public static Task<FileGatewayListResult> ListAsync(FileTarget server, string? path, CancellationToken cancellationToken = default)
    {
        return server.Protocol switch
        {
            FileProtocol.Sftp => ListSftpAsync(server, path, cancellationToken),
            FileProtocol.WebDav => ListWebDavAsync(server, path, cancellationToken),
            FileProtocol.Ftp => ListFtpAsync(server, path, cancellationToken),
            FileProtocol.Smb => ListSmbAsync(server, path, cancellationToken),
            _ => throw new InvalidOperationException("Dieser Server ist keine Dateiverbindung.")
        };
    }

    public static Task<FileGatewayFileInfo> GetFileInfoAsync(FileTarget server, string? path, CancellationToken cancellationToken = default)
    {
        return server.Protocol switch
        {
            FileProtocol.Sftp => GetSftpFileInfoAsync(server, path, cancellationToken),
            FileProtocol.WebDav => GetWebDavFileInfoAsync(server, path, cancellationToken),
            FileProtocol.Ftp => GetFtpFileInfoAsync(server, path, cancellationToken),
            FileProtocol.Smb => GetSmbFileInfoAsync(server, path, cancellationToken),
            _ => throw new InvalidOperationException("Dieser Server ist keine Dateiverbindung.")
        };
    }

    public static Task<FileGatewayDownload> DownloadAsync(FileTarget server, string? path, CancellationToken cancellationToken = default)
    {
        return server.Protocol switch
        {
            FileProtocol.Sftp => DownloadSftpAsync(server, path, cancellationToken),
            FileProtocol.WebDav => DownloadWebDavAsync(server, path, cancellationToken),
            FileProtocol.Ftp => DownloadFtpAsync(server, path, cancellationToken),
            FileProtocol.Smb => DownloadSmbAsync(server, path, cancellationToken),
            _ => throw new InvalidOperationException("Dieser Server ist keine Dateiverbindung.")
        };
    }

    public static Task UploadAsync(FileTarget server, string? path, Stream content, string fileName, CancellationToken cancellationToken = default)
    {
        return server.Protocol switch
        {
            FileProtocol.Sftp => UploadSftpAsync(server, path, content, fileName, cancellationToken),
            FileProtocol.WebDav => UploadWebDavAsync(server, path, content, fileName, cancellationToken),
            FileProtocol.Ftp => UploadFtpAsync(server, path, content, fileName, cancellationToken),
            FileProtocol.Smb => UploadSmbAsync(server, path, content, fileName, cancellationToken),
            _ => throw new InvalidOperationException("Dieser Server ist keine Dateiverbindung.")
        };
    }

    public static Task CreateFileAsync(FileTarget server, string? path, string fileName, CancellationToken cancellationToken = default)
    {
        return server.Protocol switch
        {
            FileProtocol.Sftp => CreateSftpFileAsync(server, path, fileName, cancellationToken),
            FileProtocol.WebDav => CreateWebDavFileAsync(server, path, fileName, cancellationToken),
            FileProtocol.Ftp => CreateFtpFileAsync(server, path, fileName, cancellationToken),
            FileProtocol.Smb => CreateSmbFileAsync(server, path, fileName, cancellationToken),
            _ => throw new InvalidOperationException("Dieser Server ist keine Dateiverbindung.")
        };
    }

    public static Task CreateDirectoryAsync(FileTarget server, string? path, string directoryName, CancellationToken cancellationToken = default)
    {
        return server.Protocol switch
        {
            FileProtocol.Sftp => CreateSftpDirectoryAsync(server, path, directoryName, cancellationToken),
            FileProtocol.WebDav => CreateWebDavDirectoryAsync(server, path, directoryName, cancellationToken),
            FileProtocol.Ftp => CreateFtpDirectoryAsync(server, path, directoryName, cancellationToken),
            FileProtocol.Smb => CreateSmbDirectoryAsync(server, path, directoryName, cancellationToken),
            _ => throw new InvalidOperationException("Dieser Server ist keine Dateiverbindung.")
        };
    }

    public static Task DeleteAsync(FileTarget server, string? path, CancellationToken cancellationToken = default)
    {
        return server.Protocol switch
        {
            FileProtocol.Sftp => DeleteSftpAsync(server, path, cancellationToken),
            FileProtocol.WebDav => DeleteWebDavAsync(server, path, cancellationToken),
            FileProtocol.Ftp => DeleteFtpAsync(server, path, cancellationToken),
            FileProtocol.Smb => DeleteSmbAsync(server, path, cancellationToken),
            _ => throw new InvalidOperationException("Dieser Server ist keine Dateiverbindung.")
        };
    }

    public static Task CopyRangeAsync(FileTarget server, string? path, Stream output, long offset, long length, CancellationToken cancellationToken = default)
    {
        if (length <= 0)
        {
            return Task.CompletedTask;
        }

        return server.Protocol switch
        {
            FileProtocol.Sftp => CopySftpRangeAsync(server, path, output, offset, length, cancellationToken),
            FileProtocol.WebDav => CopyWebDavRangeAsync(server, path, output, offset, length, cancellationToken),
            FileProtocol.Ftp => CopyFtpRangeAsync(server, path, output, offset, length, cancellationToken),
            FileProtocol.Smb => CopySmbRangeAsync(server, path, output, offset, length, cancellationToken),
            _ => throw new InvalidOperationException("Dieser Server ist keine Dateiverbindung.")
        };
    }

    private static Task<FileGatewayListResult> ListSftpAsync(
        FileTarget server,
        string? path,
        CancellationToken cancellationToken)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var virtualPath = NormalizeVirtualPath(path);
            var remotePath = ToRemotePosixPath(server.FileRootPath, virtualPath);

            using var client = CreateSftpClient(server);
            client.Connect();

            var entries = client
                .ListDirectory(remotePath)
                .Where(entry => entry.Name is not "." and not "..")
                .OrderByDescending(entry => entry.IsDirectory)
                .ThenBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(entry => new FileGatewayEntry(
                    entry.Name,
                    CombineVirtualPath(virtualPath, entry.Name),
                    entry.IsDirectory,
                    entry.IsDirectory ? null : entry.Length,
                    entry.LastWriteTimeUtc == default
                        ? null
                        : new DateTimeOffset(entry.LastWriteTimeUtc, TimeSpan.Zero))
                {
                    IsLink = entry.IsSymbolicLink,
                })
                .ToList();

            return new FileGatewayListResult(virtualPath, ParentVirtualPath(virtualPath), entries);
        }, cancellationToken);
    }

    private static Task<FileGatewayDownload> DownloadSftpAsync(
        FileTarget server,
        string? path,
        CancellationToken cancellationToken)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var virtualPath = NormalizeVirtualPath(path);
            var remotePath = ToRemotePosixPath(server.FileRootPath, virtualPath);
            var content = new MemoryStream();

            using var client = CreateSftpClient(server);
            client.Connect();
            client.DownloadFile(remotePath, content);
            content.Position = 0;

            return new FileGatewayDownload(content, FileNameFromPath(virtualPath), ContentTypeFromPath(virtualPath));
        }, cancellationToken);
    }

    private static Task<FileGatewayFileInfo> GetSftpFileInfoAsync(
        FileTarget server,
        string? path,
        CancellationToken cancellationToken)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var virtualPath = NormalizeVirtualPath(path);
            EnsureNotRootPath(virtualPath);
            var remotePath = ToRemotePosixPath(server.FileRootPath, virtualPath);

            using var client = CreateSftpClient(server);
            client.Connect();
            var attributes = client.GetAttributes(remotePath);
            if (attributes.IsDirectory)
            {
                throw new InvalidOperationException("Ordner koennen nicht gestreamt werden.");
            }

            return new FileGatewayFileInfo(
                FileNameFromPath(virtualPath),
                ContentTypeFromPath(virtualPath),
                attributes.Size);
        }, cancellationToken);
    }

    private static Task CopySftpRangeAsync(
        FileTarget server,
        string? path,
        Stream output,
        long offset,
        long length,
        CancellationToken cancellationToken)
    {
        return Task.Run(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var virtualPath = NormalizeVirtualPath(path);
            EnsureNotRootPath(virtualPath);
            var remotePath = ToRemotePosixPath(server.FileRootPath, virtualPath);

            using var client = CreateSftpClient(server);
            client.Connect();
            await using var input = client.OpenRead(remotePath);
            input.Seek(offset, SeekOrigin.Begin);
            await CopyExactlyAsync(input, output, length, cancellationToken);
        }, cancellationToken);
    }

    private static Task UploadSftpAsync(
        FileTarget server,
        string? path,
        Stream content,
        string fileName,
        CancellationToken cancellationToken)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = NormalizeVirtualPath(path);
            var remotePath = ToRemotePosixPath(server.FileRootPath, CombineVirtualPath(directory, CleanLeafName(fileName)));

            using var client = CreateSftpClient(server);
            client.Connect();
            client.UploadFile(content, remotePath, true);
        }, cancellationToken);
    }

    private static Task CreateSftpFileAsync(
        FileTarget server,
        string? path,
        string fileName,
        CancellationToken cancellationToken)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = NormalizeVirtualPath(path);
            var remotePath = ToRemotePosixPath(server.FileRootPath, CombineVirtualPath(directory, CleanLeafName(fileName)));

            using var client = CreateSftpClient(server);
            client.Connect();
            if (client.Exists(remotePath))
            {
                throw new InvalidOperationException("Die Datei existiert bereits.");
            }

            using var empty = new MemoryStream();
            client.UploadFile(empty, remotePath, false);
        }, cancellationToken);
    }

    private static Task CreateSftpDirectoryAsync(
        FileTarget server,
        string? path,
        string directoryName,
        CancellationToken cancellationToken)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var remotePath = ToRemotePosixPath(
                server.FileRootPath,
                CombineVirtualPath(NormalizeVirtualPath(path), CleanLeafName(directoryName)));

            using var client = CreateSftpClient(server);
            client.Connect();
            client.CreateDirectory(remotePath);
        }, cancellationToken);
    }

    private static Task DeleteSftpAsync(FileTarget server, string? path, CancellationToken cancellationToken)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var virtualPath = NormalizeVirtualPath(path);
            EnsureNotRootPath(virtualPath);
            var remotePath = ToRemotePosixPath(server.FileRootPath, virtualPath);

            using var client = CreateSftpClient(server);
            client.Connect();
            // Found in the listing of its folder and deleted as listed: every call of the client that takes a path follows a symbolic link first, and
            // would delete what the link leads to - with everything in it.
            var name = FileNameFromPath(virtualPath);
            var entry = client.ListDirectory(ParentVirtualPath(remotePath)).FirstOrDefault(candidate => candidate.Name == name)
                ?? throw new RemoteFileException(RemoteFileFailure.NotFound, "Datei wurde nicht gefunden.");
            DeleteSftpEntry(client, entry, cancellationToken);
        }, cancellationToken);
    }

    private static void DeleteSftpEntry(SftpClient client, Renci.SshNet.Sftp.ISftpFile entry, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // A link to a folder is no folder here.
        if (entry.IsDirectory)
        {
            foreach (var child in client.ListDirectory(entry.FullName).Where(child => child.Name is not "." and not ".."))
            {
                DeleteSftpEntry(client, child, cancellationToken);
            }
        }

        entry.Delete();
    }

    private static async Task<FileGatewayListResult> ListFtpAsync(
        FileTarget server,
        string? path,
        CancellationToken cancellationToken)
    {
        var virtualPath = NormalizeVirtualPath(path);
        var remotePath = FtpPath(server.FileRootPath, virtualPath);
        using var client = CreateFtpClient(server);
        await client.Connect(cancellationToken);

        // Many servers answer a listing of a missing folder with an empty one, and that of a file with the file itself: either would pass for a
        // folder - and copying or moving a file would make a folder out of it.
        if (virtualPath != "/" && !await client.DirectoryExists(remotePath, cancellationToken))
        {
            throw new RemoteFileException(RemoteFileFailure.NotFound, "Der Ordner wurde nicht gefunden.");
        }

        var listing = await FtpListingAsync(client, remotePath, cancellationToken);
        var entries = listing
            .Where(item => item.Name is not "." and not "..")
            .OrderByDescending(item => item.Type == FtpObjectType.Directory)
            .ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(item => new FileGatewayEntry(
                item.Name,
                CombineVirtualPath(virtualPath, item.Name),
                item.Type == FtpObjectType.Directory,
                item.Type == FtpObjectType.Directory || item.Size < 0 ? null : item.Size,
                item.Modified == default ? null : new DateTimeOffset(item.Modified))
            {
                IsLink = item.Type == FtpObjectType.Link,
            })
            .ToList();

        await client.Disconnect(cancellationToken);
        return new FileGatewayListResult(virtualPath, ParentVirtualPath(virtualPath), entries);
    }

    // With the names that begin with a dot: a server without MLSD leaves them out unless it is asked for them ("LIST -a"), and what is not listed is
    // left behind when a folder is copied. A server that does not know "-a" lists nothing for it, so an empty answer is asked for once more.
    private static async Task<FtpListItem[]> FtpListingAsync(AsyncFtpClient client, string remotePath, CancellationToken cancellationToken)
    {
        try
        {
            var listing = await client.GetListing(remotePath, FtpListOption.AllFiles, cancellationToken);
            if (listing.Length > 0)
            {
                return listing;
            }
        }
        catch (FluentFTP.Exceptions.FtpCommandException exception) when (exception.CompletionCode?.StartsWith('5') == true)
        {
            // Or it refuses the command ("501 Invalid number of arguments").
        }

        return await client.GetListing(remotePath, cancellationToken);
    }

    private static async Task<FileGatewayDownload> DownloadFtpAsync(
        FileTarget server,
        string? path,
        CancellationToken cancellationToken)
    {
        var virtualPath = NormalizeVirtualPath(path);
        var remotePath = FtpPath(server.FileRootPath, virtualPath);
        var content = new MemoryStream();

        using var client = CreateFtpClient(server);
        await client.Connect(cancellationToken);
        if (!await client.DownloadStream(content, remotePath, token: cancellationToken))
        {
            throw new EndOfStreamException("Die Datei endet frueher als angekuendigt.");
        }

        await client.Disconnect(cancellationToken);
        content.Position = 0;

        return new FileGatewayDownload(content, FileNameFromPath(virtualPath), ContentTypeFromPath(virtualPath));
    }

    private static async Task<FileGatewayFileInfo> GetFtpFileInfoAsync(
        FileTarget server,
        string? path,
        CancellationToken cancellationToken)
    {
        var virtualPath = NormalizeVirtualPath(path);
        EnsureNotRootPath(virtualPath);
        var remotePath = FtpPath(server.FileRootPath, virtualPath);

        using var client = CreateFtpClient(server);
        await client.Connect(cancellationToken);
        var length = await client.GetFileSize(remotePath, -1, cancellationToken);
        await client.Disconnect(cancellationToken);
        if (length < 0)
        {
            throw new InvalidOperationException("Die Dateigroesse konnte nicht ermittelt werden.");
        }

        return new FileGatewayFileInfo(
            FileNameFromPath(virtualPath),
            ContentTypeFromPath(virtualPath),
            length);
    }

    private static async Task CopyFtpRangeAsync(
        FileTarget server,
        string? path,
        Stream output,
        long offset,
        long length,
        CancellationToken cancellationToken)
    {
        var virtualPath = NormalizeVirtualPath(path);
        EnsureNotRootPath(virtualPath);
        var remotePath = FtpPath(server.FileRootPath, virtualPath);

        using var client = CreateFtpClient(server);
        await client.Connect(cancellationToken);
        await using (var input = await client.OpenRead(remotePath, FtpDataType.Binary, offset, -1, cancellationToken))
        {
            await CopyExactlyAsync(input, output, length, cancellationToken);
        }

        await client.Disconnect(cancellationToken);
    }

    private static async Task UploadFtpAsync(
        FileTarget server,
        string? path,
        Stream content,
        string fileName,
        CancellationToken cancellationToken)
    {
        var directory = NormalizeVirtualPath(path);
        var remotePath = FtpPath(server.FileRootPath, CombineVirtualPath(directory, CleanLeafName(fileName)));

        using var client = CreateFtpClient(server);
        await client.Connect(cancellationToken);
        await client.UploadStream(content, remotePath, FtpRemoteExists.Overwrite, true, token: cancellationToken);
        await client.Disconnect(cancellationToken);
    }

    private static async Task CreateFtpFileAsync(
        FileTarget server,
        string? path,
        string fileName,
        CancellationToken cancellationToken)
    {
        var directory = NormalizeVirtualPath(path);
        var remotePath = FtpPath(server.FileRootPath, CombineVirtualPath(directory, CleanLeafName(fileName)));
        using var client = CreateFtpClient(server);
        await client.Connect(cancellationToken);
        var parentListing = await FtpListingAsync(client, ParentVirtualPath(remotePath), cancellationToken);
        var existing = parentListing.FirstOrDefault(candidate =>
            string.Equals(candidate.FullName, remotePath, StringComparison.Ordinal)
            || string.Equals(candidate.Name, FileNameFromPath(remotePath), StringComparison.Ordinal));

        if (existing is not null)
        {
            throw new InvalidOperationException("Die Datei existiert bereits.");
        }

        using var empty = new MemoryStream();
        await client.UploadStream(empty, remotePath, FtpRemoteExists.Overwrite, true, token: cancellationToken);
        await client.Disconnect(cancellationToken);
    }

    private static async Task CreateFtpDirectoryAsync(
        FileTarget server,
        string? path,
        string directoryName,
        CancellationToken cancellationToken)
    {
        var remotePath = FtpPath(
            server.FileRootPath,
            CombineVirtualPath(NormalizeVirtualPath(path), CleanLeafName(directoryName)));

        using var client = CreateFtpClient(server);
        await client.Connect(cancellationToken);
        // The library says "false" for a folder that was there already as well as for one the server refused.
        if (!await client.CreateDirectory(remotePath, cancellationToken) && !await client.DirectoryExists(remotePath, cancellationToken))
        {
            throw new RemoteFileException(RemoteFileFailure.Denied, "Der Ordner konnte nicht angelegt werden.");
        }

        await client.Disconnect(cancellationToken);
    }

    private static async Task DeleteFtpAsync(FileTarget server, string? path, CancellationToken cancellationToken)
    {
        var virtualPath = NormalizeVirtualPath(path);
        EnsureNotRootPath(virtualPath);
        var remotePath = FtpPath(server.FileRootPath, virtualPath);

        using var client = CreateFtpClient(server);
        await client.Connect(cancellationToken);
        var item = (await FtpListingAsync(client, ParentVirtualPath(remotePath), cancellationToken))
            .FirstOrDefault(candidate => string.Equals(candidate.FullName, remotePath, StringComparison.Ordinal)
                || string.Equals(candidate.Name, FileNameFromPath(remotePath), StringComparison.Ordinal));

        if (item?.Type == FtpObjectType.Directory)
        {
            await DeleteFtpFolderAsync(client, remotePath, cancellationToken);
        }
        else
        {
            await client.DeleteFile(remotePath, cancellationToken);
        }

        await client.Disconnect(cancellationToken);
    }

    // Not the library's DeleteDirectory: that leaves names with a dot in front out - and stops at the folder, with everything else in it gone - and
    // cannot do links.
    private static async Task DeleteFtpFolderAsync(AsyncFtpClient client, string remotePath, CancellationToken cancellationToken)
    {
        foreach (var item in (await FtpListingAsync(client, remotePath, cancellationToken)).Where(item => item.Name is not "." and not ".."))
        {
            var child = remotePath.TrimEnd('/') + "/" + item.Name;
            if (Uri.UnescapeDataString(child) != child || child.Any(char.IsControl))
            {
                throw new InvalidOperationException("Dateien mit diesem Namen (% und zwei Zeichen) gehen ueber FTP nicht.");
            }

            if (item.Type == FtpObjectType.Directory)
            {
                await DeleteFtpFolderAsync(client, child, cancellationToken);
            }
            else
            {
                await client.DeleteFile(child, cancellationToken);
            }
        }

        var reply = await client.Execute("RMD " + remotePath, cancellationToken);
        if (!reply.Success)
        {
            throw new FluentFTP.Exceptions.FtpCommandException(reply);
        }
    }

    // The FTP library decodes "%41" in every path it is given, some of them twice, so such a name would lead to another file ("%41.txt" to "A.txt").
    // Refused, before the wrong one is replaced or deleted; "100 %.txt" is none of these.
    private static string FtpPath(string? configuredRoot, string virtualPath)
    {
        var path = ToRemotePosixPath(configuredRoot, virtualPath);
        return Uri.UnescapeDataString(path) == path
            ? path
            : throw new InvalidOperationException("Dateien mit diesem Namen (% und zwei Zeichen) gehen ueber FTP nicht.");
    }

    private static Task<FileGatewayListResult> ListSmbAsync(
        FileTarget server,
        string? path,
        CancellationToken cancellationToken)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var virtualPath = NormalizeVirtualPath(path);
            using var session = SmbSession.Connect(server);
            var smbPath = ResolveSmbPath(server, virtualPath);

            if (string.IsNullOrWhiteSpace(smbPath.ShareName))
            {
                var shares = session.Client.ListShares(out var shareStatus);
                CheckSmbStatus(shareStatus, "SMB-Shares lesen");
                var shareEntries = shares
                    .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase)
                    .Select(name => new FileGatewayEntry(name, CombineVirtualPath("/", name), true, null, null))
                    .ToList();

                return new FileGatewayListResult("/", "/", shareEntries);
            }

            using var tree = session.TreeConnect(smbPath.ShareName);
            var entries = SmbStore.List(tree.Store, smbPath.Path)
                .OrderByDescending(item => item.Entry.FileAttributes.HasFlag(SmbFileAttributes.Directory))
                .ThenBy(item => item.Entry.FileName, StringComparer.CurrentCultureIgnoreCase)
                .Select(item => new FileGatewayEntry(
                    item.Entry.FileName,
                    CombineVirtualPath(virtualPath, item.Entry.FileName),
                    item.Entry.FileAttributes.HasFlag(SmbFileAttributes.Directory),
                    item.Entry.FileAttributes.HasFlag(SmbFileAttributes.Directory) ? null : item.Entry.EndOfFile,
                    item.Entry.LastWriteTime == default
                        ? null
                        : new DateTimeOffset(DateTime.SpecifyKind(item.Entry.LastWriteTime, DateTimeKind.Utc)))
                {
                    IsLink = item.IsLink,
                })
                .ToList();

            return new FileGatewayListResult(virtualPath, ParentVirtualPath(virtualPath), entries);
        }, cancellationToken);
    }

    private static Task<FileGatewayDownload> DownloadSmbAsync(
        FileTarget server,
        string? path,
        CancellationToken cancellationToken)
    {
        return Task.Run(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var virtualPath = NormalizeVirtualPath(path);
            EnsureNotRootPath(virtualPath);
            var smbPath = ResolveSmbPath(server, virtualPath);
            if (string.IsNullOrWhiteSpace(smbPath.ShareName))
            {
                throw new InvalidOperationException("Bitte zuerst einen SMB-Share auswaehlen.");
            }

            var content = new MemoryStream();
            using var session = SmbSession.Connect(server);
            using var tree = session.TreeConnect(smbPath.ShareName);
            object? fileHandle = null;

            try
            {
                var status = tree.Store.CreateFile(
                    out fileHandle,
                    out _,
                    smbPath.Path,
                    AccessMask.GENERIC_READ,
                    SmbFileAttributes.Normal,
                    ShareAccess.Read,
                    CreateDisposition.FILE_OPEN,
                    CreateOptions.FILE_NON_DIRECTORY_FILE | CreateOptions.FILE_SEQUENTIAL_ONLY,
                    null!);
                CheckSmbStatus(status, "SMB-Datei oeffnen");

                await SmbStore.ReadAsync(tree.Store, fileHandle!, content, 0, null, SmbReadSize(tree), cancellationToken);
            }
            finally
            {
                if (fileHandle is not null)
                {
                    tree.Store.CloseFile(fileHandle);
                }
            }

            content.Position = 0;
            return new FileGatewayDownload(content, FileNameFromPath(virtualPath), ContentTypeFromPath(virtualPath));
        }, cancellationToken);
    }

    private static async Task<FileGatewayFileInfo> GetSmbFileInfoAsync(
        FileTarget server,
        string? path,
        CancellationToken cancellationToken)
    {
        var virtualPath = NormalizeVirtualPath(path);
        EnsureNotRootPath(virtualPath);
        var parentPath = ParentVirtualPath(virtualPath);
        var listing = await ListSmbAsync(server, parentPath, cancellationToken);
        var entry = listing.Entries.FirstOrDefault(candidate =>
            string.Equals(candidate.Path, virtualPath, StringComparison.OrdinalIgnoreCase));

        if (entry is null)
        {
            throw new RemoteFileException(RemoteFileFailure.NotFound, "Datei wurde nicht gefunden.");
        }

        if (entry.IsDirectory)
        {
            throw new InvalidOperationException("Ordner koennen nicht gestreamt werden.");
        }

        return new FileGatewayFileInfo(
            FileNameFromPath(virtualPath),
            ContentTypeFromPath(virtualPath),
            entry.Size ?? 0);
    }

    private static Task CopySmbRangeAsync(
        FileTarget server,
        string? path,
        Stream output,
        long offset,
        long length,
        CancellationToken cancellationToken)
    {
        return Task.Run(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var virtualPath = NormalizeVirtualPath(path);
            EnsureNotRootPath(virtualPath);
            var smbPath = ResolveSmbPath(server, virtualPath);
            if (string.IsNullOrWhiteSpace(smbPath.ShareName))
            {
                throw new InvalidOperationException("Bitte zuerst einen SMB-Share auswaehlen.");
            }

            using var session = SmbSession.Connect(server);
            using var tree = session.TreeConnect(smbPath.ShareName);
            object? fileHandle = null;

            try
            {
                var status = tree.Store.CreateFile(
                    out fileHandle,
                    out _,
                    smbPath.Path,
                    AccessMask.GENERIC_READ,
                    SmbFileAttributes.Normal,
                    ShareAccess.Read,
                    CreateDisposition.FILE_OPEN,
                    CreateOptions.FILE_NON_DIRECTORY_FILE | CreateOptions.FILE_SEQUENTIAL_ONLY,
                    null!);
                CheckSmbStatus(status, "SMB-Datei oeffnen");

                await SmbStore.ReadAsync(tree.Store, fileHandle!, output, offset, length, SmbReadSize(tree), cancellationToken);
            }
            finally
            {
                if (fileHandle is not null)
                {
                    tree.Store.CloseFile(fileHandle);
                }
            }
        }, cancellationToken);
    }

    private static int SmbReadSize(SmbTree tree) => Math.Min(SmbChunkSize, Math.Max(65536, (int)tree.Store.MaxReadSize));

    private static Task UploadSmbAsync(
        FileTarget server,
        string? path,
        Stream content,
        string fileName,
        CancellationToken cancellationToken)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = NormalizeVirtualPath(path);
            var targetPath = CombineVirtualPath(directory, CleanLeafName(fileName));
            var smbPath = ResolveSmbPath(server, targetPath);
            if (string.IsNullOrWhiteSpace(smbPath.ShareName))
            {
                throw new InvalidOperationException("Bitte zuerst einen SMB-Share auswaehlen.");
            }

            using var session = SmbSession.Connect(server);
            using var tree = session.TreeConnect(smbPath.ShareName);
            object? fileHandle = null;

            try
            {
                var status = tree.Store.CreateFile(
                    out fileHandle,
                    out _,
                    smbPath.Path,
                    AccessMask.GENERIC_WRITE,
                    SmbFileAttributes.Normal,
                    ShareAccess.None,
                    CreateDisposition.FILE_OVERWRITE_IF,
                    CreateOptions.FILE_NON_DIRECTORY_FILE,
                    null!);
                CheckSmbStatus(status, "SMB-Datei erstellen");

                var buffer = new byte[Math.Min(SmbChunkSize, Math.Max(65536, (int)tree.Store.MaxWriteSize))];
                long offset = 0;
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var read = content.Read(buffer, 0, buffer.Length);
                    if (read <= 0)
                    {
                        break;
                    }

                    var payload = read == buffer.Length ? buffer : buffer[..read];
                    SmbStore.Write(tree.Store, fileHandle!, offset, payload);
                    offset += payload.Length;
                }
            }
            finally
            {
                if (fileHandle is not null)
                {
                    tree.Store.CloseFile(fileHandle);
                }
            }
        }, cancellationToken);
    }

    private static Task CreateSmbFileAsync(
        FileTarget server,
        string? path,
        string fileName,
        CancellationToken cancellationToken)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var targetPath = CombineVirtualPath(NormalizeVirtualPath(path), CleanLeafName(fileName));
            var smbPath = ResolveSmbPath(server, targetPath);
            if (string.IsNullOrWhiteSpace(smbPath.ShareName))
            {
                throw new InvalidOperationException("Bitte zuerst einen SMB-Share auswaehlen.");
            }

            var parentPath = ParentVirtualPath(targetPath);
            var parentEntries = ListSmbAsync(server, parentPath, cancellationToken).GetAwaiter().GetResult().Entries;
            if (parentEntries.Any(entry => string.Equals(entry.Path, targetPath, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException("Die Datei existiert bereits.");
            }

            using var session = SmbSession.Connect(server);
            using var tree = session.TreeConnect(smbPath.ShareName);
            object? fileHandle = null;

            try
            {
                var status = tree.Store.CreateFile(
                    out fileHandle,
                    out _,
                    smbPath.Path,
                    AccessMask.GENERIC_WRITE,
                    SmbFileAttributes.Normal,
                    ShareAccess.None,
                    CreateDisposition.FILE_CREATE,
                    CreateOptions.FILE_NON_DIRECTORY_FILE,
                    null!);
                CheckSmbStatus(status, "SMB-Datei erstellen");
            }
            finally
            {
                if (fileHandle is not null)
                {
                    tree.Store.CloseFile(fileHandle);
                }
            }
        }, cancellationToken);
    }

    private static Task CreateSmbDirectoryAsync(
        FileTarget server,
        string? path,
        string directoryName,
        CancellationToken cancellationToken)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var targetPath = CombineVirtualPath(NormalizeVirtualPath(path), CleanLeafName(directoryName));
            var smbPath = ResolveSmbPath(server, targetPath);
            if (string.IsNullOrWhiteSpace(smbPath.ShareName))
            {
                throw new InvalidOperationException("Bitte zuerst einen SMB-Share auswaehlen.");
            }

            using var session = SmbSession.Connect(server);
            using var tree = session.TreeConnect(smbPath.ShareName);
            object? directoryHandle = null;
            try
            {
                var status = tree.Store.CreateFile(
                    out directoryHandle,
                    out _,
                    smbPath.Path,
                    AccessMask.GENERIC_WRITE,
                    SmbFileAttributes.Directory,
                    ShareAccess.None,
                    CreateDisposition.FILE_CREATE,
                    CreateOptions.FILE_DIRECTORY_FILE,
                    null!);
                CheckSmbStatus(status, "SMB-Ordner erstellen");
            }
            finally
            {
                if (directoryHandle is not null)
                {
                    tree.Store.CloseFile(directoryHandle);
                }
            }
        }, cancellationToken);
    }

    private static Task DeleteSmbAsync(FileTarget server, string? path, CancellationToken cancellationToken)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var virtualPath = NormalizeVirtualPath(path);
            EnsureNotRootPath(virtualPath);
            var smbPath = ResolveSmbPath(server, virtualPath);
            if (string.IsNullOrWhiteSpace(smbPath.ShareName))
            {
                throw new InvalidOperationException("Ein SMB-Share kann nicht geloescht werden.");
            }

            if (string.IsNullOrWhiteSpace(smbPath.Path))
            {
                throw new InvalidOperationException("Ein SMB-Share kann nicht geloescht werden.");
            }

            using var session = SmbSession.Connect(server);
            using var tree = session.TreeConnect(smbPath.ShareName);
            SmbStore.Delete(tree.Store, smbPath.Path, cancellationToken);
        }, cancellationToken);
    }

    // All of it, or an exception: whoever deletes the original afterwards relies on that.
    public static async Task CopyExactlyAsync(
        Stream input,
        Stream output,
        long length,
        CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        try
        {
            var remaining = length;
            while (remaining > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var read = await input.ReadAsync(
                    buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)),
                    cancellationToken);
                if (read <= 0)
                {
                    throw new EndOfStreamException("Die Datei endet frueher als angekuendigt.");
                }

                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                remaining -= read;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    // Where an SSH login lands after connecting. Used to pre-fill the target folder when files are
    // sent into a live SSH session: guacd exposes that session's SFTP with "/" as its root, so the
    // client has to name an absolute path, and dropping a file into "/" fails for anyone but root.
    public static Task<string> GetSftpHomeDirectoryAsync(FileTarget server, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var client = CreateSftpClient(server);
            client.Connect();
            var home = client.WorkingDirectory;
            return string.IsNullOrWhiteSpace(home) ? "/" : home;
        }, cancellationToken);
    }

    // --- WebDAV -----------------------------------------------------------------------------------
    //
    // Plain HTTP with the methods WebDAV adds: PROPFIND to list, MKCOL to create a folder, PUT, GET
    // and DELETE for the rest. No library for this - the four verbs and a little XML are less code
    // than wiring one up, and nothing here needs locking or versioning.
    //
    // Host may be a full URL (https://cloud.example/remote.php/dav) or just a name, in which case the
    // port decides the scheme. The configured root is prepended to every path, exactly like the other
    // providers treat FileRootPath.

    private static readonly HttpClient WebDavStrict = NewWebDavClient(relaxed: false);

    // Only used when the connection is explicitly marked as "ignore certificate".
    private static readonly HttpClient WebDavRelaxed = NewWebDavClient(relaxed: true);

    private static readonly XNamespace Dav = "DAV:";

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string Host, int Port, bool Relaxed), HttpClient> WebDavDialed = new();

    // WebDAV through a relay or tunnel: the URL (and the certificate's name) stay the server's, the TCP connection goes to the dial address.
    private static HttpClient WebDavThrough(FileTarget server) =>
        WebDavDialed.GetOrAdd((server.ConnectHost, server.ConnectPort, server.IgnoreCertificate), key =>
            NewWebDavClient(key.Relaxed, async (_, cancellationToken) =>
            {
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(key.Host, key.Port, cancellationToken);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            }));

    // Without a time for the whole request: WebDavSend watches over that (WebDavPatience).
    internal static HttpClient NewWebDavClient(bool relaxed, Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>>? connect = null)
    {
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(15),
            ConnectCallback = connect,
            // One client serves everybody: a cookie of one account's session would go along with the next account's request.
            UseCookies = false,
        };
        if (relaxed)
        {
            handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
        }

        return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    // SMB on another port than 445 (a relay, a tunnel): SMBLibrary 1.5 has that only as an internal overload - used when it is there,
    // otherwise only 445 works.
    private static bool ConnectSmb(SMB2Client client, FileTarget server)
    {
        var port = server.ConnectPort;
        if (port == 445)
        {
            return client.Connect(server.ConnectHost, SMBTransportType.DirectTCPTransport);
        }

        var withPort = typeof(SMB2Client).GetMethod("Connect", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
            [typeof(System.Net.IPAddress), typeof(SMBTransportType), typeof(int)]);
        if (withPort is null)
        {
            throw new InvalidOperationException("SMB geht mit dieser Bibliothek nur ueber Port 445.");
        }

        var address = System.Net.IPAddress.TryParse(server.ConnectHost, out var parsed)
            ? parsed
            : System.Net.Dns.GetHostAddresses(server.ConnectHost).First();
        return (bool)withPort.Invoke(client, [address, SMBTransportType.DirectTCPTransport, port])!;
    }

    private static async Task<FileGatewayListResult> ListWebDavAsync(FileTarget server, string? path, CancellationToken cancellationToken)
    {
        var virtualPath = NormalizeVirtualPath(path);
        using var request = WebDavRequest(server, "PROPFIND", virtualPath, true);
        request.Headers.Add("Depth", "1");
        request.Content = new StringContent(
            """<?xml version="1.0"?><d:propfind xmlns:d="DAV:"><d:prop><d:resourcetype/><d:getcontentlength/><d:getlastmodified/></d:prop></d:propfind>""",
            Encoding.UTF8,
            "application/xml");

        using var response = await WebDavSend(server, request, cancellationToken);
        var document = XDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var self = WebDavHrefPath(WebDavBaseUri(server) + WebDavAbsolutePath(server, virtualPath));

        var entries = new List<FileGatewayEntry>();
        foreach (var item in document.Descendants(Dav + "response"))
        {
            var href = (item.Element(Dav + "href")?.Value ?? "").Trim();
            if (href.Length == 0)
            {
                continue;
            }

            var trimmed = WebDavHrefPath(href);

            // The listing includes the folder itself; only its contents are wanted. Compared for
            // equality, not with EndsWith: at the root the folder's own path is empty, and every entry
            // ends with an empty string - which silently emptied the whole listing.
            var properties = item.Descendants(Dav + "prop").FirstOrDefault();
            var isDirectory = properties?.Element(Dav + "resourcetype")?.Element(Dav + "collection") is not null;
            if (string.Equals(trimmed, self, StringComparison.Ordinal))
            {
                // Some servers answer for a file too, slash or not. It must not pass for an empty folder: copying or moving it would make one of it.
                if (virtualPath != "/" && !item.Descendants(Dav + "collection").Any())
                {
                    throw new RemoteFileException(RemoteFileFailure.Other, "Das ist kein Ordner.");
                }

                continue;
            }

            // Decoded above, once: a file may be called "100%25".
            var name = trimmed.Split('/').LastOrDefault() ?? "";
            if (name.Length == 0)
            {
                continue;
            }

            entries.Add(new FileGatewayEntry(
                name,
                CombineVirtualPath(virtualPath, name),
                isDirectory,
                long.TryParse(properties?.Element(Dav + "getcontentlength")?.Value, out var size) ? size : null,
                DateTimeOffset.TryParse(properties?.Element(Dav + "getlastmodified")?.Value, out var modified) ? modified : null));
        }

        return new FileGatewayListResult(
            virtualPath,
            ParentVirtualPath(virtualPath),
            entries
                .OrderByDescending(entry => entry.IsDirectory)
                .ThenBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList());
    }

    // The path an answer names, decoded once (a file may be called "100%25") and without a slash at the end. Servers write either a whole URL or just
    // the path. Without the Uri class: to it "/dav/a%20b" is a file on this machine on Linux, and it encodes the "%" of such a path a second time.
    internal static string WebDavHrefPath(string href)
    {
        var path = href;
        if (href.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || href.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            var slash = href.IndexOf('/', href.IndexOf("://", StringComparison.Ordinal) + 3);
            path = slash < 0 ? "" : href[slash..];
        }

        return Uri.UnescapeDataString(path).TrimEnd('/');
    }

    private static async Task<FileGatewayFileInfo> GetWebDavFileInfoAsync(FileTarget server, string? path, CancellationToken cancellationToken)
    {
        var virtualPath = NormalizeVirtualPath(path);
        using var request = WebDavRequest(server, "HEAD", virtualPath, false);
        using var response = await WebDavSend(server, request, cancellationToken);

        return new FileGatewayFileInfo(
            FileNameFromPath(virtualPath),
            ContentTypeFromPath(virtualPath),
            response.Content.Headers.ContentLength ?? FileGatewayFileInfo.UnknownLength);
    }

    private static async Task CopyWebDavRangeAsync(
        FileTarget server,
        string? path,
        Stream output,
        long offset,
        long length,
        CancellationToken cancellationToken)
    {
        using var request = WebDavRequest(server, "GET", NormalizeVirtualPath(path), false);
        request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(offset, offset + length - 1);
        using var response = await WebDavSend(server, request, cancellationToken);
        await using var content = await response.Content.ReadAsStreamAsync(cancellationToken);
        if (offset > 0 && response.StatusCode != System.Net.HttpStatusCode.PartialContent)
        {
            // A server that does not know ranges sends the file from its beginning.
            await CopyExactlyAsync(content, Stream.Null, offset, cancellationToken);
        }

        await CopyExactlyAsync(content, output, length, cancellationToken);
    }

    private static async Task<FileGatewayDownload> DownloadWebDavAsync(FileTarget server, string? path, CancellationToken cancellationToken)
    {
        var virtualPath = NormalizeVirtualPath(path);
        using var request = WebDavRequest(server, "GET", virtualPath, false);
        var response = await WebDavSend(server, request, cancellationToken);

        return new FileGatewayDownload(
            await response.Content.ReadAsStreamAsync(cancellationToken),
            FileNameFromPath(virtualPath),
            ContentTypeFromPath(virtualPath))
        {
            // Neither a length nor chunks: then the answer ends where the connection does, for whatever reason.
            IsEndKnown = response.Content.Headers.ContentLength is not null || response.Headers.TransferEncodingChunked == true || response.Version.Major >= 2,
        };
    }

    private static async Task UploadWebDavAsync(
        FileTarget server,
        string? path,
        Stream content,
        string fileName,
        CancellationToken cancellationToken)
    {
        var target = CombineVirtualPath(NormalizeVirtualPath(path), SafeFileName(fileName));
        using var request = WebDavRequest(server, "PUT", target, false);
        using var response = await WebDavSend(server, request, cancellationToken, content);
    }

    private static async Task CreateWebDavFileAsync(FileTarget server, string? path, string fileName, CancellationToken cancellationToken)
    {
        var target = CombineVirtualPath(NormalizeVirtualPath(path), SafeFileName(fileName));
        using var request = WebDavRequest(server, "PUT", target, false);
        request.Content = new ByteArrayContent([]);
        using var response = await WebDavSend(server, request, cancellationToken);
    }

    private static async Task CreateWebDavDirectoryAsync(FileTarget server, string? path, string directoryName, CancellationToken cancellationToken)
    {
        var target = CombineVirtualPath(NormalizeVirtualPath(path), SafeFileName(directoryName));
        using var request = WebDavRequest(server, "MKCOL", target, true);
        using var response = await WebDavSend(server, request, cancellationToken);
    }

    private static async Task DeleteWebDavAsync(FileTarget server, string? path, CancellationToken cancellationToken)
    {
        var virtualPath = NormalizeVirtualPath(path);
        try
        {
            using var request = WebDavRequest(server, "DELETE", virtualPath, false);
            using var response = await WebDavSend(server, request, cancellationToken);
        }
        catch (InvalidOperationException)
        {
            // A folder without its slash: many servers redirect (301), and the redirect loses the login - again as a folder.
            using var request = WebDavRequest(server, "DELETE", virtualPath, true);
            using var response = await WebDavSend(server, request, cancellationToken);
        }
    }

    private static HttpRequestMessage WebDavRequest(FileTarget server, string method, string virtualPath, bool directory)
    {
        var path = WebDavAbsolutePath(server, virtualPath);
        if (directory && !path.EndsWith('/'))
        {
            // Collections are addressed with a trailing slash; some servers answer 301 without it.
            path += "/";
        }

        var request = new HttpRequestMessage(new HttpMethod(method), WebDavBaseUri(server) + path);
        if (!string.IsNullOrWhiteSpace(server.UserName))
        {
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
                "Basic",
                Convert.ToBase64String(Encoding.UTF8.GetBytes($"{server.UserName}:{server.Password}")));
        }

        return request;
    }

    // Tests take less.
    internal static WebDavPatience Patience { get; set; } = WebDavPatience.Default;

    private static async Task<HttpResponseMessage> WebDavSend(FileTarget server, HttpRequestMessage request, CancellationToken cancellationToken, Stream? upload = null)
    {
        var client = server.DialHost.Length > 0 ? WebDavThrough(server) : server.IgnoreCertificate ? WebDavRelaxed : WebDavStrict;
        var limit = Patience.For(request.Method);
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        patience.CancelAfter(limit);
        if (upload is not null)
        {
            request.Content = new StreamContent(new WebDavPatience.WatchedStream(upload, patience, limit));
            if (upload.CanSeek)
            {
                request.Content.Headers.ContentLength = upload.Length - upload.Position;
            }
        }

        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, patience.Token);
        }
        // Also the client's own time for connecting, which comes as a cancellation nobody asked for.
        catch (Exception exception) when ((patience.IsCancellationRequested || exception is OperationCanceledException) && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Der WebDAV-Server antwortet nicht mehr.", exception);
        }

        // 207 answers a listing; to anything else it says that a part of it failed.
        if (!response.IsSuccessStatusCode || ((int)response.StatusCode == 207 && request.Method.Method != "PROPFIND"))
        {
            // The status is what a WebDAV server tells us; passing it on beats a generic failure.
            var failure = (int)response.StatusCode switch
            {
                401 or 407 => RemoteFileFailure.SignIn,
                403 => RemoteFileFailure.Denied,
                404 or 410 => RemoteFileFailure.NotFound,
                // Making a folder: 405 says something of that name is there, 409 that the folder above it is missing.
                405 when request.Method.Method == "MKCOL" => RemoteFileFailure.Exists,
                409 => RemoteFileFailure.NotFound,
                412 when request.Method.Method == "MOVE" => RemoteFileFailure.Exists,
                502 or 503 or 504 => RemoteFileFailure.Unreachable,
                _ => RemoteFileFailure.Other,
            };
            var status = (int)response.StatusCode;
            var words = $"WebDAV: {status} {response.ReasonPhrase}";
            response.Dispose();
            throw new WebDavStatusException(failure, status, words);
        }

        return response;
    }

    private static string WebDavBaseUri(FileTarget server)
    {
        var host = (server.Host ?? "").Trim().TrimEnd('/');
        if (host.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || host.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return host;
        }

        var scheme = server.Port == 443 ? "https" : "http";
        var port = server.Port is 80 or 443 or 0 ? "" : $":{server.Port}";
        return $"{scheme}://{host}{port}";
    }

    private static string WebDavAbsolutePath(FileTarget server, string virtualPath)
    {
        var root = (server.FileRootPath ?? "").Replace('\\', '/').Trim('/');
        var relative = NormalizeVirtualPath(virtualPath).Trim('/');
        var parts = new[] { root, relative }.Where(part => part.Length > 0);
        var joined = string.Join('/', parts);

        return "/" + string.Join('/', joined
            .Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(Uri.EscapeDataString));
    }

    public static string SafeFileName(string name)
    {
        var cleaned = Path.GetFileName((name ?? "").Trim().Replace('\\', '/'));
        if (string.IsNullOrWhiteSpace(cleaned) || cleaned is "." or "..")
        {
            throw new InvalidOperationException("Ungueltiger Name.");
        }

        return cleaned;
    }

    private static SftpClient CreateSftpClient(FileTarget server)
    {
        if (string.IsNullOrWhiteSpace(server.UserName))
        {
            throw new InvalidOperationException("SFTP benoetigt einen Ziel-Benutzer.");
        }

        return new SftpClient(SshLogin.For(server.ConnectHost, server.ConnectPort, server.UserName, server.Password, server.PrivateKey));
    }

    private static AsyncFtpClient CreateFtpClient(FileTarget server)
    {
        return new AsyncFtpClient(server.ConnectHost, server.UserName, server.Password, server.ConnectPort);
    }

    private static void CheckSmbStatus(NTStatus status, string operation) => SmbStore.Check(status, operation);

    public static string ToRemotePosixPath(string? configuredRoot, string virtualPath)
    {
        var root = NormalizeRemoteRoot(configuredRoot);
        if (virtualPath == "/")
        {
            return root;
        }

        return root == "/"
            ? virtualPath
            : $"{root}/{virtualPath.TrimStart('/')}";
    }

    public static string NormalizeRemoteRoot(string? path)
    {
        var root = (path ?? "").Trim().Replace('\\', '/');
        if (string.IsNullOrWhiteSpace(root))
        {
            return "/";
        }

        if (!root.StartsWith('/'))
        {
            root = "/" + root;
        }

        var trimmed = root.TrimEnd('/');
        return string.IsNullOrEmpty(trimmed) ? "/" : trimmed;
    }

    public static string NormalizeVirtualPath(string? path)
    {
        var value = (path ?? "/").Replace('\\', '/');
        var parts = new List<string>();
        foreach (var rawPart in value.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (rawPart == ".")
            {
                continue;
            }

            if (rawPart == "..")
            {
                if (parts.Count > 0)
                {
                    parts.RemoveAt(parts.Count - 1);
                }

                continue;
            }

            parts.Add(rawPart);
        }

        return parts.Count == 0 ? "/" : "/" + string.Join('/', parts);
    }

    public static string ParentVirtualPath(string path)
    {
        path = NormalizeVirtualPath(path);
        if (path == "/")
        {
            return "/";
        }

        var index = path.LastIndexOf('/');
        return index <= 0 ? "/" : path[..index];
    }

    public static string CombineVirtualPath(string basePath, string name)
    {
        var cleanedName = CleanLeafName(name);
        var normalizedBase = NormalizeVirtualPath(basePath);
        return normalizedBase == "/" ? "/" + cleanedName : normalizedBase + "/" + cleanedName;
    }

    public static string CleanLeafName(string? name)
    {
        var cleaned = (name ?? "").Trim().Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "";
        if (string.IsNullOrWhiteSpace(cleaned) || cleaned is "." or "..")
        {
            throw new InvalidOperationException("Ungueltiger Datei- oder Ordnername.");
        }

        return cleaned;
    }

    public static string FileNameFromPath(string path)
    {
        return NormalizeVirtualPath(path).Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "download.bin";
    }

    public static string ContentTypeFromPath(string path)
    {
        return Path.GetExtension(FileNameFromPath(path)).ToLowerInvariant() switch
        {
            ".txt" or ".log" or ".ini" or ".cfg" => "text/plain; charset=utf-8",
            ".md" => "text/markdown; charset=utf-8",
            ".csv" => "text/csv; charset=utf-8",
            ".json" => "application/json",
            ".xml" => "application/xml",
            ".html" or ".htm" => "text/html; charset=utf-8",
            ".css" => "text/css; charset=utf-8",
            ".js" => "text/javascript; charset=utf-8",
            ".pdf" => "application/pdf",
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".svg" => "image/svg+xml",
            ".mp4" => "video/mp4",
            ".m4v" => "video/x-m4v",
            ".mov" => "video/quicktime",
            ".mkv" => "video/x-matroska",
            ".avi" => "video/x-msvideo",
            ".mpg" or ".mpeg" => "video/mpeg",
            ".webm" => "video/webm",
            ".mp3" => "audio/mpeg",
            ".m4a" => "audio/mp4",
            ".aac" => "audio/aac",
            ".flac" => "audio/flac",
            ".ogg" or ".oga" => "audio/ogg",
            ".opus" => "audio/ogg",
            ".wav" => "audio/wav",
            _ => "application/octet-stream"
        };
    }

    public static void EnsureNotRootPath(string path)
    {
        if (NormalizeVirtualPath(path) == "/")
        {
            throw new InvalidOperationException("Der Root-Pfad kann nicht fuer diese Aktion verwendet werden.");
        }
    }

    private static SmbResolvedPath ResolveSmbPath(FileTarget server, string virtualPath)
    {
        var root = SmbConfiguredRoot.Parse(server);
        var virtualParts = NormalizeVirtualPath(virtualPath)
            .Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (string.IsNullOrWhiteSpace(root.ShareName))
        {
            var share = virtualParts.FirstOrDefault() ?? "";
            var sharePath = string.Join('\\', virtualParts.Skip(1));
            return new SmbResolvedPath(share, sharePath);
        }

        var pathParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(root.BasePath))
        {
            pathParts.AddRange(root.BasePath.Split('\\', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }

        pathParts.AddRange(virtualParts);
        return new SmbResolvedPath(root.ShareName, string.Join('\\', pathParts));
    }

    private sealed record SmbResolvedPath(string ShareName, string Path);

    private sealed record SmbConfiguredRoot(string ShareName, string BasePath)
    {
        public static SmbConfiguredRoot Parse(FileTarget server)
        {
            var raw = (server.FileRootPath ?? "").Trim();
            if (string.IsNullOrWhiteSpace(raw))
            {
                return new SmbConfiguredRoot("", "");
            }

            var normalized = raw.Replace('\\', '/');
            var parts = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            if ((normalized.StartsWith("//", StringComparison.Ordinal) || normalized.StartsWith("/", StringComparison.Ordinal))
                && parts.Count > 1
                && string.Equals(parts[0], server.Host, StringComparison.OrdinalIgnoreCase))
            {
                parts.RemoveAt(0);
            }

            var share = parts.FirstOrDefault() ?? "";
            var basePath = string.Join('\\', parts.Skip(1));
            return new SmbConfiguredRoot(share, basePath);
        }
    }

    private sealed class SmbSession : IDisposable
    {
        private SmbSession(SMB2Client client)
        {
            Client = client;
        }

        public SMB2Client Client { get; }

        public static SmbSession Connect(FileTarget server)
        {
            var client = new SMB2Client();
            if (!ConnectSmb(client, server))
            {
                throw new RemoteFileException(RemoteFileFailure.Unreachable, "SMB-Verbindung konnte nicht aufgebaut werden.");
            }

            var loginStatus = client.Login(server.Domain, server.UserName, server.Password);
            if (loginStatus != NTStatus.STATUS_SUCCESS)
            {
                client.Disconnect();
                throw new RemoteFileException(RemoteFileFailure.SignIn, $"SMB-Anmeldung fehlgeschlagen: {loginStatus}");
            }

            return new SmbSession(client);
        }

        public SmbTree TreeConnect(string shareName)
        {
            if (string.IsNullOrWhiteSpace(shareName))
            {
                throw new InvalidOperationException("Bitte einen SMB-Share angeben oder auswaehlen.");
            }

            var fileStore = Client.TreeConnect(shareName, out var status);
            CheckSmbStatus(status, "SMB-Share verbinden");
            if (fileStore is not SMB2FileStore store)
            {
                fileStore.Disconnect();
                throw new InvalidOperationException("SMB-Dateizugriff wird fuer diesen Server nicht unterstuetzt.");
            }

            return new SmbTree(store);
        }

        public void Dispose()
        {
            try
            {
                Client.Logoff();
            }
            finally
            {
                Client.Disconnect();
            }
        }
    }

    private sealed class SmbTree : IDisposable
    {
        public SmbTree(SMB2FileStore store)
        {
            Store = store;
        }

        public SMB2FileStore Store { get; }

        public void Dispose()
        {
            Store.Disconnect();
        }
    }
}
