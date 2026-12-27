using System.Net.Http;
using FluentFTP.Exceptions;
using Matgate.Files;
using Matgate.Models;
using Matgate.Services;
using Renci.SshNet.Common;

namespace Matgate.Web;

// Copying, moving and renaming within one connection, for the browser's file manager and for apps.
//
// A move is the server's own rename wherever that works. Only otherwise it is a copy after which the original goes - and that one is deleted when, and
// only when, every file is known to have arrived whole and the original still is what was copied.
public static partial class EndpointMapping
{
    private const int MaxTreeEntries = 100_000;
    private const int MaxTreeDepth = 64;

    // What a file server can answer a request with that is no mistake of ours: SFTP, FTP and HTTP have exceptions of their own.
    private static bool IsServerFailure(Exception exception) =>
        exception is InvalidOperationException or IOException or SshException or FtpException or HttpRequestException or TimeoutException
            or UnauthorizedAccessException or System.Net.Sockets.SocketException;

    // An entry of a tree; Relative is its way from the top ("" for the top itself).
    private sealed record TreeEntry(FileGatewayEntry Entry, string Relative, bool IsFolder);

    // The entry of a path, from its folder's listing: whether something is a folder is never guessed from a failure - a server that is busy for a
    // moment would make a file of it. What is not listed can only be a file that answers to its name.
    private static async Task<FileGatewayEntry> FileEntryAsync(ServerEndpoint server, IFileGatewayService files, string path, CancellationToken cancellationToken)
    {
        var entries = (await files.ListAsync(server, ParentVirtualPathForEndpoint(path), cancellationToken)).Entries;
        if ((entries.FirstOrDefault(entry => entry.Path == path)
            ?? (server.Protocol == ServerProtocol.Smb ? entries.FirstOrDefault(entry => string.Equals(entry.Path, path, StringComparison.OrdinalIgnoreCase)) : null)) is { } found)
        {
            return found;
        }

        var info = await files.GetFileInfoAsync(server, path, cancellationToken);
        return new FileGatewayEntry(FileNameFromVirtualPath(path), path, false, info.Length < 0 ? null : info.Length, null);
    }

    // Everything under a path, looked at before anything is written - so a copy never finds itself. Links to folders are refused, or followed for a
    // download: what they lead to may be the whole server, or the folder they lie in.
    private static async Task<IReadOnlyList<TreeEntry>> ReadTreeAsync(
        ServerEndpoint server, IFileGatewayService files, string path, bool followLinks, CancellationToken cancellationToken)
    {
        var tree = new List<TreeEntry>();

        async Task AddAsync(FileGatewayEntry entry, string relative, int depth)
        {
            if (tree.Count >= MaxTreeEntries || depth > MaxTreeDepth)
            {
                throw new InvalidOperationException("Zu viele Dateien auf einmal.");
            }

            var isFolder = entry.IsDirectory || (entry.IsLink && await LeadsToFolderAsync(server, files, entry.Path, cancellationToken));
            if (isFolder && entry.IsLink && !followLinks)
            {
                throw new InvalidOperationException($"„{entry.Name}“ ist eine Verknüpfung auf einen Ordner und kann nicht kopiert werden.");
            }

            tree.Add(new TreeEntry(entry, relative, isFolder));
            if (!isFolder)
            {
                return;
            }

            var paths = new HashSet<string>(StringComparer.Ordinal);
            foreach (var child in (await files.ListAsync(server, entry.Path, cancellationToken)).Entries)
            {
                // MatGate's paths drop spaces around a name and take a backslash for a slash: such an entry's path leads to another one, or nowhere.
                if (!followLinks && (FileNameFromVirtualPath(child.Path) != child.Name || !paths.Add(child.Path)))
                {
                    throw new InvalidOperationException($"Mit dem Namen „{child.Name}“ kann MatGate nicht umgehen.");
                }

                await AddAsync(child, relative.Length == 0 ? child.Name : relative + "/" + child.Name, depth + 1);
            }
        }

        await AddAsync(await FileEntryAsync(server, files, path, cancellationToken), "", 0);
        return tree;
    }

    private static async Task<bool> LeadsToFolderAsync(ServerEndpoint server, IFileGatewayService files, string path, CancellationToken cancellationToken)
    {
        try
        {
            await files.GetFileInfoAsync(server, path, cancellationToken);
            return false;
        }
        catch (Exception exception) when (IsServerFailure(exception))
        {
            if (await TryListFilesAsync(server, files, path, cancellationToken) is not null)
            {
                return true;
            }

            throw; // It leads nowhere.
        }
    }

    // A whole file, and how long it was. An exception when that is not certain. `listed`: the length its folder's listing says.
    private static async Task<long> ReadWholeFileAsync(
        ServerEndpoint server, IFileGatewayService files, string path, long? listed, Stream output, CancellationToken cancellationToken)
    {
        if (server.Protocol != ServerProtocol.WebDav)
        {
            var info = await files.GetFileInfoAsync(server, path, cancellationToken);
            var start = output.CanSeek ? output.Position : 0;
            await files.CopyRangeAsync(server, path, output, 0, info.Length, cancellationToken);
            return !output.CanSeek || output.Position - start == info.Length ? info.Length : throw CutOff(path);
        }

        // WebDAV: in one request, because asked for the length alone a server may say nothing.
        var download = await files.DownloadAsync(server, path, cancellationToken);
        await using var content = download.Content;
        var length = await CopyCountedAsync(content, output, cancellationToken);
        return listed is { } expected ? (length == expected ? length : throw CutOff(path)) : download.IsEndKnown ? length : throw CutOff(path);
    }

    private static EndOfStreamException CutOff(string path) => new($"„{FileNameFromVirtualPath(path)}“ kam nicht vollständig an.");

    private static async Task<long> CopyCountedAsync(Stream input, Stream output, CancellationToken cancellationToken)
    {
        var buffer = new byte[128 * 1024];
        long count = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            count += read;
        }

        return count;
    }

    private static string TreePlace(string top, string relative) => relative.Length == 0 ? top : top + "/" + relative;

    // Writes a tree under another path; the answer is every file written there with its length.
    private static async Task<IReadOnlyDictionary<string, long>> CopyTreeAsync(
        ServerEndpoint server, IFileGatewayService files, IReadOnlyList<TreeEntry> tree, string destination, CancellationToken cancellationToken)
    {
        await EnsureDirectoryPathAsync(server, files, ParentVirtualPathForEndpoint(destination), cancellationToken);
        var written = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var item in tree)
        {
            var place = TreePlace(destination, item.Relative);
            var folder = ParentVirtualPathForEndpoint(place);
            if (item.IsFolder)
            {
                try
                {
                    await files.CreateDirectoryAsync(server, folder, FileNameFromVirtualPath(place), cancellationToken);
                }
                catch (Exception exception) when (IsServerFailure(exception))
                {
                    // Existing directories are fine; later file operations will surface real failures.
                }

                continue;
            }

            var tempPath = Path.GetTempFileName();
            try
            {
                await using var temp = new FileStream(
                    tempPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None, bufferSize: 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                var length = await ReadWholeFileAsync(server, files, item.Entry.Path, item.Entry.Size, temp, cancellationToken);
                await temp.FlushAsync(cancellationToken);
                temp.Position = 0;
                await files.UploadAsync(server, folder, temp, FileNameFromVirtualPath(place), cancellationToken);
                written[place] = length;
            }
            finally
            {
                TryDeleteTempFile(tempPath);
            }
        }

        return written;
    }

    // Asks the server for what was written: every folder there, every file as long as it was. An exception where that is not so.
    private static async Task ProveCopyAsync(
        ServerEndpoint server, IFileGatewayService files, IReadOnlyList<TreeEntry> tree, string destination, IReadOnlyDictionary<string, long> written,
        CancellationToken cancellationToken)
    {
        foreach (var item in tree.Where(item => item.IsFolder))
        {
            await files.ListAsync(server, TreePlace(destination, item.Relative), cancellationToken);
        }

        foreach (var folder in written.GroupBy(file => ParentVirtualPathForEndpoint(file.Key)))
        {
            var entries = (await files.ListAsync(server, folder.Key, cancellationToken)).Entries;
            foreach (var (place, length) in folder)
            {
                var entry = entries.FirstOrDefault(candidate => candidate.Path == place);
                long? there = entry is { IsLink: false, IsDirectory: false } ? entry.Size : null;
                if (there is null && await files.GetFileInfoAsync(server, place, cancellationToken) is { Length: >= 0 } info)
                {
                    there = info.Length;
                }

                if (there is null)
                {
                    // A server that never says how long a file is: then it is read once more.
                    var download = await files.DownloadAsync(server, place, cancellationToken);
                    await using var content = download.Content;
                    there = await CopyCountedAsync(content, Stream.Null, cancellationToken);
                }

                if (there != length)
                {
                    throw CutOff(place);
                }
            }
        }
    }

    // Whether the original is still what was read: also a name for the very same file (a folder that is a link) shows here, as the copy changed it.
    private static bool IsSameTree(IReadOnlyList<TreeEntry> before, IReadOnlyList<TreeEntry> after)
    {
        static HashSet<(string, bool, bool, long?, DateTimeOffset?)> Entries(IReadOnlyList<TreeEntry> tree) =>
            [.. tree.Select(item => (item.Relative, item.IsFolder, item.Entry.IsLink, item.Entry.Size, item.IsFolder ? null : item.Entry.ModifiedAt))];
        return Entries(before).SetEquals(Entries(after));
    }

    // Whether everything that was read is still there, by name.
    private static async Task<bool> IsStillThereAsync(ServerEndpoint server, IFileGatewayService files, string path, IReadOnlyList<TreeEntry> tree)
    {
        try
        {
            var now = (await ReadTreeAsync(server, files, path, followLinks: false, CancellationToken.None)).Select(item => (item.Relative, item.IsFolder)).ToHashSet();
            return tree.All(item => now.Contains((item.Relative, item.IsFolder)));
        }
        catch (Exception exception) when (IsServerFailure(exception))
        {
            return false;
        }
    }

    // Two paths can be the same entry (a folder that is a link, one folder shared under two names). Then both are listed alike.
    private static async Task<bool> MayBeSameEntryAsync(ServerEndpoint server, IFileGatewayService files, string path, string other, CancellationToken cancellationToken)
    {
        var one = await FileEntryAsync(server, files, path, cancellationToken);
        var two = await FileEntryAsync(server, files, other, cancellationToken);
        return one.IsDirectory == two.IsDirectory && one.Size == two.Size && one.ModifiedAt == two.ModifiedAt;
    }

    private static async Task CopyPathAsync(
        ServerEndpoint server, IFileGatewayService files, string sourcePath, string destinationPath, CancellationToken cancellationToken)
    {
        (sourcePath, destinationPath) = TransferPaths(sourcePath, destinationPath);
        await CopyTreeAsync(server, files, await ReadTreeAsync(server, files, sourcePath, followLinks: false, cancellationToken), destinationPath, cancellationToken);
    }

    // `replace`: a file that is there is written over, as the browser's file manager always did; otherwise `exists`. `distinct`: what is there is known
    // not to be the source itself.
    private static async Task MovePathAsync(
        ServerEndpoint server, IFileGatewayService files, string sourcePath, string destinationPath, bool replace, CancellationToken cancellationToken,
        bool distinct = false)
    {
        (sourcePath, destinationPath) = TransferPaths(sourcePath, destinationPath);
        try
        {
            if (await files.RenameAsync(server, sourcePath, destinationPath, cancellationToken))
            {
                return;
            }
        }
        catch (RemoteFileException exception) when (replace && exception.Failure == RemoteFileFailure.Exists)
        {
            // Copied over it.
        }

        if (replace && !distinct && await IsListedAsync(server, files, destinationPath, cancellationToken)
            && await MayBeSameEntryAsync(server, files, sourcePath, destinationPath, cancellationToken))
        {
            // Copied over itself and deleted, it would be gone. Under a third name it shows whether the other one is still there.
            await MoveByThirdNameAsync(server, files, sourcePath, destinationPath, replace, cancellationToken);
            return;
        }

        var tree = await ReadTreeAsync(server, files, sourcePath, followLinks: false, cancellationToken);
        var name = FileNameFromVirtualPath(destinationPath);
        var isNew = await TryListFilesAsync(server, files, ParentVirtualPathForEndpoint(destinationPath), cancellationToken) is { } siblings
            && !siblings.Entries.Any(entry => string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase));
        try
        {
            var written = await CopyTreeAsync(server, files, tree, destinationPath, cancellationToken);
            await ProveCopyAsync(server, files, tree, destinationPath, written, cancellationToken);
            if (!IsSameTree(tree, await ReadTreeAsync(server, files, sourcePath, followLinks: false, cancellationToken)))
            {
                throw new IOException($"„{FileNameFromVirtualPath(sourcePath)}“ hat sich beim Verschieben geändert. Das Original bleibt.");
            }
        }
        catch when (isNew)
        {
            // Half a copy beside the original helps nobody. But the original may be gone by now (a server that said it cannot rename and did it all the
            // same, somebody else): then this is all there is.
            try
            {
                if (await IsStillThereAsync(server, files, sourcePath, tree))
                {
                    await files.DeleteAsync(server, destinationPath, CancellationToken.None);
                }
            }
            catch (Exception exception) when (IsServerFailure(exception))
            {
            }

            throw;
        }

        // From here on it is finished, whether somebody still waits for the answer or not.
        await files.DeleteAsync(server, sourcePath, CancellationToken.None);
    }

    // Only capitals change. Where the server does not tell them apart, both names are the same entry, and deleting the original would delete the copy:
    // so, when the server cannot simply rename it, by way of a third name.
    private static async Task RenameCapitalsAsync(
        ServerEndpoint server, IFileGatewayService files, string path, string destinationPath, bool replace, CancellationToken cancellationToken)
    {
        try
        {
            if (await files.RenameAsync(server, path, destinationPath, cancellationToken))
            {
                return;
            }
        }
        catch (RemoteFileException exception) when (replace && exception.Failure == RemoteFileFailure.Exists)
        {
            // Two entries after all, and the other one is replaced.
        }

        await MoveByThirdNameAsync(server, files, path, destinationPath, replace, cancellationToken);
    }

    private static async Task<bool> IsListedAsync(ServerEndpoint server, IFileGatewayService files, string path, CancellationToken cancellationToken) =>
        await TryListFilesAsync(server, files, ParentVirtualPathForEndpoint(path), cancellationToken) is { } folder
        && folder.Entries.Any(entry => string.Equals(entry.Path, path, StringComparison.OrdinalIgnoreCase));

    private static async Task MoveByThirdNameAsync(
        ServerEndpoint server, IFileGatewayService files, string path, string destinationPath, bool replace, CancellationToken cancellationToken)
    {
        var between = destinationPath + ".matgate-" + Guid.NewGuid().ToString("N")[..8];
        await MovePathAsync(server, files, path, between, replace: false, cancellationToken);
        try
        {
            await MovePathAsync(server, files, between, destinationPath, replace, CancellationToken.None, distinct: true);
        }
        catch (Exception exception) when (IsServerFailure(exception))
        {
            var isBack = false;
            try
            {
                isBack = await files.RenameAsync(server, between, path, CancellationToken.None);
            }
            catch (Exception back) when (IsServerFailure(back))
            {
            }

            // Without the exception inside: its reason would hide where the content is.
            throw new InvalidOperationException(isBack
                ? $"Das Umbenennen ging nicht, der alte Name ist geblieben: {exception.Message}"
                : $"Das Umbenennen ging nicht zu Ende. Der Inhalt heißt jetzt „{FileNameFromVirtualPath(between)}“: {exception.Message}");
        }
    }

    private static (string Source, string Destination) TransferPaths(string sourcePath, string destinationPath)
    {
        sourcePath = NormalizeVirtualPathForEndpoint(sourcePath);
        destinationPath = NormalizeVirtualPathForEndpoint(destinationPath);
        return sourcePath == "/" || destinationPath == "/"
            ? throw new InvalidOperationException("Der Root-Pfad kann nicht fuer diese Aktion verwendet werden.")
            : (sourcePath, destinationPath);
    }
}
