using System.Text.Json.Serialization;

namespace Matgate.Models;

public sealed record FileGatewayEntry(
    string Name,
    string Path,
    bool IsDirectory,
    long? Size,
    DateTimeOffset? ModifiedAt)
{
    /// <summary>Only leads somewhere else (symbolic link, junction). What is there belongs to another place: it is not deleted or moved with the link.</summary>
    [JsonIgnore]
    public bool IsLink { get; init; }
}

public sealed record FileGatewayListResult(
    string Path,
    string ParentPath,
    IReadOnlyList<FileGatewayEntry> Entries);

public sealed record FileGatewayDownload(
    Stream Content,
    string FileName,
    string ContentType)
{
    /// <summary>False: a connection that breaks looks like the end of the file.</summary>
    public bool IsEndKnown { get; init; } = true;
}

public sealed record FileGatewayFileInfo(
    string FileName,
    string ContentType,
    long Length)
{
    /// <summary>The <see cref="Length"/> of a file whose server does not say how long it is (WebDAV). Not 0: that would be an empty file.</summary>
    public const long UnknownLength = -1;
}
