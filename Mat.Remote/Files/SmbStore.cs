using SMBLibrary;
using SmbFileAttributes = SMBLibrary.FileAttributes;

namespace Matgate.Files;

// What RemoteFiles does on a share, on the library's interface instead of its client: so the ways that can lose files (a read that breaks off, a
// junction, a rename) have tests without a server.
internal static class SmbStore
{
    private const AccessMask ReadAttributes = (AccessMask)0x80;
    private const NTStatus NotSameDevice = (NTStatus)0xC00000D4;
    private const ShareAccess ShareAll = ShareAccess.Read | ShareAccess.Write | ShareAccess.Delete;

    private const uint MountPoint = 0xA0000003;
    private const uint SymbolicLink = 0xA000000C;
    private const uint LinuxSymbolicLink = 0xA000001D;

    public static void Check(NTStatus status, string operation)
    {
        if (status != NTStatus.STATUS_SUCCESS)
        {
            var failure = status switch
            {
                NTStatus.STATUS_OBJECT_NAME_NOT_FOUND or NTStatus.STATUS_OBJECT_PATH_NOT_FOUND or NTStatus.STATUS_NO_SUCH_FILE
                    or NTStatus.STATUS_BAD_NETWORK_NAME => RemoteFileFailure.NotFound,
                NTStatus.STATUS_OBJECT_NAME_COLLISION => RemoteFileFailure.Exists,
                NTStatus.STATUS_ACCESS_DENIED => RemoteFileFailure.Denied,
                _ => RemoteFileFailure.Other,
            };
            throw new RemoteFileException(failure, $"{operation} fehlgeschlagen: {status}");
        }
    }

    // `length` null: to the end of the file. The library gives no data for every status but success - a timeout, a lost connection, a lock of another
    // program -, so only the status says whether the file ends here.
    public static async Task ReadAsync(INTFileStore store, object handle, Stream output, long offset, long? length, int chunkSize, CancellationToken cancellationToken)
    {
        var remaining = length ?? long.MaxValue;
        while (remaining > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var status = store.ReadFile(out var data, handle, offset, (int)Math.Min(chunkSize, remaining));
            if (status != NTStatus.STATUS_END_OF_FILE)
            {
                Check(status, "SMB-Datei lesen");
            }

            if (status == NTStatus.STATUS_END_OF_FILE || data is null || data.Length == 0)
            {
                if (length is not null)
                {
                    throw new EndOfStreamException("Die Datei endet frueher als angekuendigt.");
                }

                return;
            }

            var count = (int)Math.Min(data.Length, remaining);
            await output.WriteAsync(data.AsMemory(0, count), cancellationToken);
            remaining -= count;
            offset += count;
        }
    }

    // The server may take less than it was given.
    public static void Write(INTFileStore store, object handle, long offset, byte[] data)
    {
        while (data.Length > 0)
        {
            Check(store.WriteFile(out var written, handle, offset, data), "SMB-Datei schreiben");
            if (written <= 0)
            {
                throw new IOException("SMB-Datei schreiben fehlgeschlagen: Der Server hat nichts angenommen.");
            }

            offset += written;
            data = written >= data.Length ? [] : data[written..];
        }
    }

    // A folder's entries, and which of them only lead somewhere else (junction, symbolic link).
    public static IReadOnlyList<(FileDirectoryInformation Entry, bool IsLink)> List(INTFileStore store, string path)
    {
        Check(store.CreateFile(out var handle, out _, path, AccessMask.GENERIC_READ, SmbFileAttributes.Directory, ShareAll,
            CreateDisposition.FILE_OPEN, CreateOptions.FILE_DIRECTORY_FILE, null!), "SMB-Ordner oeffnen");
        try
        {
            var entries = Query(store, handle, FileInformationClass.FileDirectoryInformation)
                .OfType<FileDirectoryInformation>()
                .Where(entry => entry.FileName is not "." and not "..")
                .ToList();
            if (!entries.Any(entry => entry.FileAttributes.HasFlag(SmbFileAttributes.ReparsePoint)))
            {
                return [.. entries.Select(entry => (entry, false))];
            }

            // A reparse point is not always a link: files kept in the cloud or deduplicated are some too. The full listing says which kind.
            var tags = new Dictionary<string, uint>(StringComparer.Ordinal);
            try
            {
                foreach (var entry in Query(store, handle, FileInformationClass.FileFullDirectoryInformation).OfType<FileFullDirectoryInformation>())
                {
                    tags[entry.FileName] = entry.EaSize;
                }
            }
            catch (RemoteFileException)
            {
                // Without the kind a folder counts as a link below.
            }

            return [.. entries.Select(entry => (entry, IsLink(entry.FileAttributes, tags.GetValueOrDefault(entry.FileName))))];
        }
        finally
        {
            store.CloseFile(handle);
        }
    }

    private static List<QueryDirectoryFileInformation> Query(INTFileStore store, object handle, FileInformationClass kind)
    {
        var status = store.QueryDirectory(out var entries, handle, "*", kind);
        if (status != NTStatus.STATUS_NO_MORE_FILES)
        {
            Check(status, "SMB-Ordner lesen");
        }

        return entries ?? [];
    }

    private static bool IsLink(SmbFileAttributes attributes, uint tag) => attributes.HasFlag(SmbFileAttributes.ReparsePoint) && tag switch
    {
        MountPoint or SymbolicLink or LinuxSymbolicLink => true,
        0 => attributes.HasFlag(SmbFileAttributes.Directory),
        _ => false,
    };

    // A folder with everything in it. A link goes as a link: what it leads to is somebody else's.
    public static void Delete(INTFileStore store, string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var attributes = Attributes(store, path);
        var isDirectory = attributes.HasFlag(SmbFileAttributes.Directory);
        var isLink = attributes.HasFlag(SmbFileAttributes.ReparsePoint) && IsLinkInItsFolder(store, path);
        Delete(store, path, isDirectory, isLink, cancellationToken);
    }

    private static void Delete(INTFileStore store, string path, bool isDirectory, bool isLink, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (isDirectory && !isLink)
        {
            foreach (var (entry, link) in List(store, path))
            {
                Delete(store, path + "\\" + entry.FileName, entry.FileAttributes.HasFlag(SmbFileAttributes.Directory), link, cancellationToken);
            }
        }

        var kind = isDirectory ? CreateOptions.FILE_DIRECTORY_FILE : CreateOptions.FILE_NON_DIRECTORY_FILE;
        Check(store.CreateFile(out var handle, out _, path, AccessMask.DELETE | AccessMask.SYNCHRONIZE,
            isDirectory ? SmbFileAttributes.Directory : SmbFileAttributes.Normal, ShareAccess.Delete, CreateDisposition.FILE_OPEN,
            kind | CreateOptions.FILE_OPEN_REPARSE_POINT | CreateOptions.FILE_DELETE_ON_CLOSE, null!), isDirectory ? "SMB-Ordner loeschen" : "SMB-Datei loeschen");
        store.CloseFile(handle);
    }

    // Of the entry itself, not of what it leads to.
    private static SmbFileAttributes Attributes(INTFileStore store, string path)
    {
        Check(store.CreateFile(out var handle, out _, path, ReadAttributes | AccessMask.SYNCHRONIZE, 0, ShareAll,
            CreateDisposition.FILE_OPEN, CreateOptions.FILE_OPEN_REPARSE_POINT, null!), "SMB-Eintrag oeffnen");
        try
        {
            Check(store.GetFileInformation(out var information, handle, FileInformationClass.FileBasicInformation), "SMB-Eintrag lesen");
            return ((FileBasicInformation)information).FileAttributes;
        }
        finally
        {
            store.CloseFile(handle);
        }
    }

    private static bool IsLinkInItsFolder(INTFileStore store, string path)
    {
        var cut = path.LastIndexOf('\\');
        var name = path[(cut + 1)..];
        try
        {
            var found = List(store, cut < 0 ? "" : path[..cut]).Where(item => string.Equals(item.Entry.FileName, name, StringComparison.OrdinalIgnoreCase)).ToList();
            return found.Count == 0 || found.Any(item => item.IsLink);
        }
        catch (RemoteFileException)
        {
            return true; // Not known: then nothing behind it is touched.
        }
    }

    // The server's own rename, which never replaces anything. False: this server cannot do it here, and nothing has changed.
    public static bool Rename(INTFileStore store, string path, string newPath)
    {
        Check(store.CreateFile(out var handle, out _, path, AccessMask.DELETE | AccessMask.SYNCHRONIZE | ReadAttributes, 0, ShareAll,
            CreateDisposition.FILE_OPEN, CreateOptions.FILE_OPEN_REPARSE_POINT, null!), "SMB-Eintrag oeffnen");
        try
        {
            var status = store.SetFileInformation(handle, new FileRenameInformationType2 { FileName = newPath, ReplaceIfExists = false });
            if (status is NotSameDevice or NTStatus.STATUS_NOT_SUPPORTED or NTStatus.STATUS_NOT_IMPLEMENTED or NTStatus.STATUS_INVALID_INFO_CLASS
                or NTStatus.STATUS_INVALID_PARAMETER)
            {
                return false;
            }

            Check(status, "SMB-Umbenennen");
            return true;
        }
        finally
        {
            store.CloseFile(handle);
        }
    }
}
