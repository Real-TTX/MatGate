namespace Matgate.Files;

/// <summary>Why a file connection said no, where it said it clearly.</summary>
public enum RemoteFileFailure
{
    /// <summary>The server cannot be reached.</summary>
    Unreachable,

    /// <summary>The server refused the sign-in.</summary>
    SignIn,

    /// <summary>The file, folder or share is not there.</summary>
    NotFound,

    /// <summary>Something of that name is there already.</summary>
    Exists,

    /// <summary>The account may not do that.</summary>
    Denied,

    /// <summary>Anything else; the message has the server's words.</summary>
    Other,
}

/// <summary>
/// A failure of <see cref="RemoteFiles"/> whose reason is known. The libraries of SFTP and FTP have exceptions of their own; SMB and WebDAV only
/// have a status, which this one carries. An InvalidOperationException, as these failures always were, for everyone who only shows the message.
/// </summary>
public class RemoteFileException(RemoteFileFailure failure, string message) : InvalidOperationException(message)
{
    public RemoteFileFailure Failure { get; } = failure;
}

/// <summary>An answer of a WebDAV server that is no success, with its status.</summary>
internal sealed class WebDavStatusException(RemoteFileFailure failure, int status, string message) : RemoteFileException(failure, message)
{
    public int Status { get; } = status;
}
