using FluentFTP;
using FluentFTP.Exceptions;
using Matgate.Models;
using Renci.SshNet.Common;

namespace Matgate.Files;

// A new name or another folder on the same connection, by the server's own rename (SFTP RENAME, FTP RNFR/RNTO, SMB, WebDAV MOVE): nothing is read,
// written or deleted, so nothing can be lost on the way.
public static partial class RemoteFiles
{
    /// <summary>
    /// Gives the entry at <paramref name="path"/> the path <paramref name="newPath"/>. Never replaces anything (a <see cref="RemoteFileException"/>
    /// with <see cref="RemoteFileFailure.Exists"/>). False: this server cannot do it there, and nothing has changed - then copying is the way.
    /// </summary>
    public static async Task<bool> RenameAsync(FileTarget server, string? path, string? newPath, CancellationToken cancellationToken = default)
    {
        var from = NormalizeVirtualPath(path);
        var to = NormalizeVirtualPath(newPath);
        EnsureNotRootPath(from);
        EnsureNotRootPath(to);
        if (from == to)
        {
            return true;
        }

        var source = await ListedAsync(server, from, cancellationToken)
            ?? throw new RemoteFileException(RemoteFileFailure.NotFound, "Datei wurde nicht gefunden.");
        // Several servers replace what is there without a word, so it is looked at before.
        if (await IsTakenAsync(server, from, to, cancellationToken))
        {
            throw new RemoteFileException(RemoteFileFailure.Exists, "Hier gibt es schon etwas mit diesem Namen.");
        }

        // A server that does not tell capitals apart may take the entry itself for something in its way.
        var capitalsOnly = string.Equals(from, to, StringComparison.OrdinalIgnoreCase);
        try
        {
            return server.Protocol switch
            {
                FileProtocol.Sftp => await RenameSftpAsync(server, from, to, cancellationToken),
                FileProtocol.WebDav => await RenameWebDavAsync(server, from, to, source.IsDirectory, cancellationToken),
                FileProtocol.Ftp => await RenameFtpAsync(server, from, to, cancellationToken),
                FileProtocol.Smb => await RenameSmbAsync(server, from, to, cancellationToken),
                _ => false,
            };
        }
        catch (Exception ex) when (IsRefusal(ex) || (capitalsOnly && ex is RemoteFileException { Failure: RemoteFileFailure.Exists }))
        {
            // "Failure" is all many servers say - another disk, a proxy in between, a command they do not know. What is there now decides.
            var before = await ListedAsync(server, from, cancellationToken) is not null;
            var after = await ListedAsync(server, to, cancellationToken) is not null;
            if (before == after)
            {
                throw;
            }

            return after;
        }
    }

    // The server answered, and said no. A connection that broke or an answer that never came is none: the server may still be at it.
    private static bool IsRefusal(Exception exception) => exception switch
    {
        SftpPermissionDeniedException or SftpPathNotFoundException => false,
        SftpException or NotSupportedException => true,
        FtpCommandException ftp => ftp.CompletionCode?.StartsWith('5') == true && !ftp.Message.Contains("denied", StringComparison.OrdinalIgnoreCase),
        // 207: a part of it was moved. The others are about the login, what is there, or a server that is busy.
        WebDavStatusException { Status: not (207 or 401 or 407 or 408 or 412 or 429 or 503 or 504) } => true,
        _ => false,
    };

    private static async Task<FileGatewayEntry?> ListedAsync(FileTarget server, string path, CancellationToken cancellationToken)
    {
        var entries = (await ListAsync(server, ParentVirtualPath(path), cancellationToken)).Entries;
        return entries.FirstOrDefault(entry => entry.Path == path)
            ?? (server.Protocol == FileProtocol.Smb ? entries.FirstOrDefault(entry => string.Equals(entry.Path, path, StringComparison.OrdinalIgnoreCase)) : null);
    }

    private static async Task<bool> IsTakenAsync(FileTarget server, string from, string to, CancellationToken cancellationToken)
    {
        var entries = (await ListAsync(server, ParentVirtualPath(to), cancellationToken)).Entries;
        if (entries.Any(entry => entry.Path == to))
        {
            return true;
        }

        // Only other capitals: what else answers to the name is the entry itself.
        if (string.Equals(from, to, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // What a listing cannot tell: whether the server tells capitals apart, and names with a dot in front, which some leave out.
        if (!FileNameFromPath(to).StartsWith('.') && !entries.Any(entry => string.Equals(entry.Path, to, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        try
        {
            await GetFileInfoAsync(server, to, cancellationToken);
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or SftpPathNotFoundException or FtpCommandException)
        {
            // Not there, or a folder.
        }

        try
        {
            await ListAsync(server, to, cancellationToken);
            return true;
        }
        catch (Exception ex) when (ex is SftpPathNotFoundException or RemoteFileException { Failure: RemoteFileFailure.NotFound })
        {
            return false;
        }
    }

    private static Task<bool> RenameSftpAsync(FileTarget server, string from, string to, CancellationToken cancellationToken)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var remotePath = ToRemotePosixPath(server.FileRootPath, from);
            using var client = CreateSftpClient(server);
            client.Connect();
            // As listed, like deleting: the client's own RenameFile follows a symbolic link and would rename what it leads to.
            var name = FileNameFromPath(from);
            var entry = client.ListDirectory(ParentVirtualPath(remotePath)).FirstOrDefault(candidate => candidate.Name == name)
                ?? throw new RemoteFileException(RemoteFileFailure.NotFound, "Datei wurde nicht gefunden.");
            entry.MoveTo(ToRemotePosixPath(server.FileRootPath, to));
            return true;
        }, cancellationToken);
    }

    private static async Task<bool> RenameFtpAsync(FileTarget server, string from, string to, CancellationToken cancellationToken)
    {
        var remotePath = FtpPath(server.FileRootPath, from);
        var newRemotePath = FtpPath(server.FileRootPath, to);
        using var client = CreateFtpClient(server);
        await client.Connect(cancellationToken);
        await client.Rename(remotePath, newRemotePath, cancellationToken);
        await client.Disconnect(cancellationToken);
        return true;
    }

    private static Task<bool> RenameSmbAsync(FileTarget server, string from, string to, CancellationToken cancellationToken)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var source = ResolveSmbPath(server, from);
            var target = ResolveSmbPath(server, to);
            if (string.IsNullOrWhiteSpace(source.Path) || string.IsNullOrWhiteSpace(target.Path))
            {
                throw new InvalidOperationException("Ein SMB-Share kann nicht umbenannt werden.");
            }

            if (!string.Equals(source.ShareName, target.ShareName, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            using var session = SmbSession.Connect(server);
            using var tree = session.TreeConnect(source.ShareName);
            return SmbStore.Rename(tree.Store, source.Path, target.Path);
        }, cancellationToken);
    }

    private static async Task<bool> RenameWebDavAsync(FileTarget server, string from, string to, bool directory, CancellationToken cancellationToken)
    {
        using var request = WebDavRequest(server, "MOVE", from, directory);
        request.Headers.TryAddWithoutValidation("Destination", WebDavBaseUri(server) + WebDavAbsolutePath(server, to) + (directory ? "/" : ""));
        request.Headers.TryAddWithoutValidation("Overwrite", "F");
        using var response = await WebDavSend(server, request, cancellationToken);
        return true;
    }
}
