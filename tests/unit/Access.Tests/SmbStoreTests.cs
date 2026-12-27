using Matgate.Files;
using SMBLibrary;
using Xunit;
using SmbFileAttributes = SMBLibrary.FileAttributes;

namespace Matgate.Access.Tests;

// What MatGate does on an SMB share, against a share in memory that answers like a Windows server.
public sealed class SmbStoreTests
{
    private const uint Junction = 0xA0000003;
    private const uint CloudFile = 0x9000001A;

    [Theory]
    [InlineData(NTStatus.STATUS_IO_TIMEOUT)]
    [InlineData(NTStatus.STATUS_INVALID_SMB)]
    [InlineData(NTStatus.STATUS_FILE_LOCK_CONFLICT)]
    public async Task A_read_that_fails_is_no_end_of_the_file(NTStatus failure)
    {
        var share = new Share { ["a.bin"] = new Item(new byte[3000]) };
        share.ReadFailure = (2000, failure);

        await Assert.ThrowsAsync<RemoteFileException>(() => SmbStore.ReadAsync(share, "a.bin", new MemoryStream(), 0, 3000, 1000, default));
        await Assert.ThrowsAsync<RemoteFileException>(() => SmbStore.ReadAsync(share, "a.bin", new MemoryStream(), 0, null, 1000, default));
    }

    [Fact]
    public async Task A_file_is_read_to_its_end_and_a_shorter_one_is_said()
    {
        var share = new Share { ["a.bin"] = new Item([.. Enumerable.Range(0, 2500).Select(value => (byte)value)]) };
        var output = new MemoryStream();
        await SmbStore.ReadAsync(share, "a.bin", output, 0, null, 1000, default);
        Assert.Equal(share["a.bin"].Content, output.ToArray());

        output = new MemoryStream();
        await SmbStore.ReadAsync(share, "a.bin", output, 100, 1200, 1000, default);
        Assert.Equal(share["a.bin"].Content![100..1300], output.ToArray());
        await Assert.ThrowsAsync<EndOfStreamException>(() => SmbStore.ReadAsync(share, "a.bin", new MemoryStream(), 0, 2501, 1000, default));
    }

    [Fact]
    public void A_write_the_server_takes_in_pieces_is_written_whole()
    {
        var share = new Share { ["a.bin"] = new Item([]) };
        share.TakesAtMost = 7;
        SmbStore.Write(share, "a.bin", 0, [.. Enumerable.Range(0, 40).Select(value => (byte)value)]);
        Assert.Equal([.. Enumerable.Range(0, 40).Select(value => (byte)value)], share["a.bin"].Content!);
    }

    private static Share WithJunction() => new()
    {
        ["Old"] = new Item(null),
        ["Old\\a.txt"] = new Item([1]),
        ["Old\\Archive"] = new Item(null, Junction, LeadsTo: "Archive"),
        ["Archive"] = new Item(null),
        ["Archive\\wichtig.txt"] = new Item([2]),
    };

    [Theory]
    [InlineData("Old")]
    [InlineData("Old\\Archive")]
    public void Deleting_a_folder_leaves_alone_what_a_junction_in_it_leads_to(string path)
    {
        var share = WithJunction();
        SmbStore.Delete(share, path, default);
        Assert.DoesNotContain("Old\\Archive", share.Keys);
        Assert.Equal(path != "Old", share.ContainsKey("Old"));
        Assert.Contains("Archive\\wichtig.txt", share.Keys);
    }

    [Fact]
    public void A_junction_is_listed_as_a_link_and_a_file_kept_in_the_cloud_is_none()
    {
        var share = WithJunction();
        share["Old\\cloud.txt"] = new Item([3], CloudFile);
        share["Old\\Cloud"] = new Item(null, CloudFile);
        share["Old\\Cloud\\b.txt"] = new Item([4], CloudFile);

        var links = SmbStore.List(share, "Old").ToDictionary(item => item.Entry.FileName, item => item.IsLink);
        Assert.Equal(new Dictionary<string, bool> { ["a.txt"] = false, ["Archive"] = true, ["cloud.txt"] = false, ["Cloud"] = false }, links);

        share.KnowsKinds = false;
        Assert.True(SmbStore.List(share, "Old").Single(item => item.Entry.FileName == "Archive").IsLink);

        share.KnowsKinds = true;
        SmbStore.Delete(share, "Old\\Cloud", default);
        Assert.DoesNotContain("Old\\Cloud", share.Keys);
    }

    [Fact]
    public void A_rename_never_replaces_and_says_when_the_server_cannot()
    {
        var share = WithJunction();
        Assert.True(SmbStore.Rename(share, "Old\\a.txt", "Old\\A.txt"));
        Assert.True(SmbStore.Rename(share, "Old\\Archive", "Link"));
        Assert.Equal("Archive", share["Link"].LeadsTo);
        Assert.Contains("Archive\\wichtig.txt", share.Keys);
        Assert.Equal(RemoteFileFailure.Exists, Assert.Throws<RemoteFileException>(() => SmbStore.Rename(share, "Old\\A.txt", "Archive\\wichtig.txt")).Failure);
        share.RenameAnswer = (NTStatus)0xC00000D4; // STATUS_NOT_SAME_DEVICE
        Assert.False(SmbStore.Rename(share, "Old\\A.txt", "b.txt"));
        share.RenameAnswer = NTStatus.STATUS_IO_TIMEOUT; // It may still happen: no reason to copy.
        Assert.Throws<RemoteFileException>(() => SmbStore.Rename(share, "Old\\A.txt", "b.txt"));
    }

    private sealed record Item(byte[]? Content, uint Tag = 0, string? LeadsTo = null)
    {
        public SmbFileAttributes Attributes => (Content is null ? SmbFileAttributes.Directory : SmbFileAttributes.Normal) | (Tag != 0 ? SmbFileAttributes.ReparsePoint : 0);
    }

    // The items by their path; a handle is the path.
    private sealed class Share() : Dictionary<string, Item>(StringComparer.Ordinal), INTFileStore
    {
        private readonly HashSet<string> _goes = [];

        public (long Offset, NTStatus Status)? ReadFailure { get; set; }

        public int TakesAtMost { get; set; } = int.MaxValue;

        public bool KnowsKinds { get; set; } = true;

        public NTStatus RenameAnswer { get; set; }

        private string Follow(string path)
        {
            foreach (var (link, item) in this.Where(entry => entry.Value.LeadsTo is not null))
            {
                if ((path + "\\").StartsWith(link + "\\", StringComparison.Ordinal))
                {
                    return item.LeadsTo + path[link.Length..];
                }
            }

            return path;
        }

        public NTStatus CreateFile(out object handle, out FileStatus fileStatus, string path, AccessMask desiredAccess, SmbFileAttributes fileAttributes,
            ShareAccess shareAccess, CreateDisposition createDisposition, CreateOptions createOptions, SecurityContext securityContext)
        {
            var itself = createOptions.HasFlag(CreateOptions.FILE_OPEN_REPARSE_POINT) && TryGetValue(path, out var link) && link.LeadsTo is not null;
            path = itself ? path : Follow(path);
            handle = path;
            fileStatus = FileStatus.FILE_OPENED;
            if (path.Length > 0 && !ContainsKey(path))
            {
                handle = null!;
                return NTStatus.STATUS_OBJECT_NAME_NOT_FOUND;
            }

            if (createOptions.HasFlag(CreateOptions.FILE_DELETE_ON_CLOSE))
            {
                if (Keys.Any(key => key.StartsWith(path + "\\", StringComparison.Ordinal)))
                {
                    return NTStatus.STATUS_DIRECTORY_NOT_EMPTY;
                }

                _goes.Add(path);
            }

            return NTStatus.STATUS_SUCCESS;
        }

        public NTStatus CloseFile(object handle)
        {
            if (_goes.Remove((string)handle))
            {
                Remove((string)handle);
            }

            return NTStatus.STATUS_SUCCESS;
        }

        public NTStatus ReadFile(out byte[] data, object handle, long offset, int maxCount)
        {
            data = null!;
            if (ReadFailure is { } failure && offset >= failure.Offset)
            {
                return failure.Status;
            }

            var content = this[(string)handle].Content!;
            if (offset >= content.Length)
            {
                return NTStatus.STATUS_END_OF_FILE;
            }

            data = content[(int)offset..(int)Math.Min(content.Length, offset + maxCount)];
            return NTStatus.STATUS_SUCCESS;
        }

        public NTStatus WriteFile(out int numberOfBytesWritten, object handle, long offset, byte[] data)
        {
            numberOfBytesWritten = Math.Min(TakesAtMost, data.Length);
            this[(string)handle] = new Item([.. this[(string)handle].Content![..(int)offset], .. data[..numberOfBytesWritten]]);
            return NTStatus.STATUS_SUCCESS;
        }

        public NTStatus QueryDirectory(out List<QueryDirectoryFileInformation> result, object handle, string fileName, FileInformationClass informationClass)
        {
            result = [];
            var full = informationClass == FileInformationClass.FileFullDirectoryInformation;
            if (full && !KnowsKinds)
            {
                return NTStatus.STATUS_INVALID_INFO_CLASS;
            }

            var folder = (string)handle;
            foreach (var (path, item) in this.Where(entry => entry.Key.Contains('\\') ? entry.Key[..entry.Key.LastIndexOf('\\')] == folder : folder.Length == 0))
            {
                var name = path[(path.LastIndexOf('\\') + 1)..];
                result.Add(full
                    ? new FileFullDirectoryInformation { FileName = name, FileAttributes = item.Attributes, EaSize = item.Tag }
                    : new FileDirectoryInformation { FileName = name, FileAttributes = item.Attributes, EndOfFile = item.Content?.Length ?? 0 });
            }

            return NTStatus.STATUS_NO_MORE_FILES;
        }

        public NTStatus GetFileInformation(out FileInformation result, object handle, FileInformationClass informationClass)
        {
            result = new FileBasicInformation { FileAttributes = this[(string)handle].Attributes };
            return NTStatus.STATUS_SUCCESS;
        }

        public NTStatus SetFileInformation(object handle, FileInformation information)
        {
            var rename = Assert.IsType<FileRenameInformationType2>(information);
            Assert.False(rename.ReplaceIfExists);
            if (RenameAnswer != NTStatus.STATUS_SUCCESS)
            {
                return RenameAnswer;
            }

            if (ContainsKey(rename.FileName))
            {
                return NTStatus.STATUS_OBJECT_NAME_COLLISION;
            }

            Remove((string)handle, out var item);
            this[rename.FileName] = item!;
            return NTStatus.STATUS_SUCCESS;
        }

        public NTStatus FlushFileBuffers(object handle) => throw new NotSupportedException();

        public NTStatus LockFile(object handle, long byteOffset, long length, bool exclusiveLock) => throw new NotSupportedException();

        public NTStatus UnlockFile(object handle, long byteOffset, long length) => throw new NotSupportedException();

        public NTStatus GetFileSystemInformation(out FileSystemInformation result, FileSystemInformationClass informationClass) => throw new NotSupportedException();

        public NTStatus SetFileSystemInformation(FileSystemInformation information) => throw new NotSupportedException();

        public NTStatus GetSecurityInformation(out SecurityDescriptor result, object handle, SecurityInformation securityInformation) => throw new NotSupportedException();

        public NTStatus SetSecurityInformation(object handle, SecurityInformation securityInformation, SecurityDescriptor securityDescriptor) =>
            throw new NotSupportedException();

        public NTStatus NotifyChange(out object ioRequest, object handle, NotifyChangeFilter completionFilter, bool watchTree, int outputBufferSize,
            OnNotifyChangeCompleted onNotifyChangeCompleted, object context) => throw new NotSupportedException();

        public NTStatus Cancel(object ioRequest) => throw new NotSupportedException();

        public NTStatus DeviceIOControl(object handle, uint ctlCode, byte[] input, out byte[] output, int maxOutputLength) => throw new NotSupportedException();
    }
}
