namespace Matgate.Display.Rdp;

// Farms of terminal servers: a connection broker decides which server a session belongs on, and the server that was
// asked first sends the client there (MS-RDPBCGR 1.3.8). That is a new connection from the beginning, made with what
// the redirection says; the channels, the picture and whoever shows them stay.
public sealed partial class RdpClient
{
    // More hops than any farm needs.
    private const int MaxRedirections = 5;

    // Where to connect and as whom: from the options, until a redirection says otherwise.
    private string _host;
    private string _userName;
    private string _domain;
    private string _password;

    // Only after a redirection: the other server's addresses, its name, what the load balancer goes by, the session
    // there, and what the farm gave us in the place of a password.
    private IReadOnlyList<string> _targets = [];
    private string? _serverName;
    private byte[]? _routingToken;
    private uint _redirectedSession;
    private byte[]? _redirectedPassword;

    private RdpLicensing _licensing;

    private sealed class RedirectedException(RdpRedirection redirection) : Exception("The session is on another server.")
    {
        public RdpRedirection Redirection { get; } = redirection;
    }

    private RdpLicensing NewLicensing() => new(_options.LicenseStore, _userName, _options.ClientName, _log);

    // Takes over what the redirection says; the next connection goes by it.
    internal void Follow(RdpRedirection redirection)
    {
        if (redirection.Targets.Count > 0 && !RdpRedirection.IsTunnel(_options.Host))
        {
            _targets = redirection.Targets;
            _serverName = redirection.ServerName;
            _routingToken = null;
        }
        else if (redirection.RoutingToken is not null)
        {
            // The same address again; the token leads on from there.
            _targets = [];
            _routingToken = redirection.RoutingToken;
        }
        else if (redirection.Targets.Count > 0)
        {
            throw new RdpException(
                "The session is on another server of the farm (" + (redirection.ServerName ?? redirection.Targets[0])
                + "), which this connection's tunnel does not reach. Make a connection to that server.");
        }
        else
        {
            throw new RdpException("The RDP server passes the session on to another one, but does not say where.");
        }

        _redirectedSession = redirection.SessionId;
        if (redirection.UserName is { } user)
        {
            _userName = user;
            _domain = redirection.Domain ?? _domain;
        }

        _redirectedPassword = redirection.Password;
        if (_password.Length == 0 && redirection.PasswordText is { } password)
        {
            // Signed in on the server's own screen: with this the other server can be asked properly.
            _password = password;
        }

        _log?.Invoke("the session is on another server of the farm: "
            + (_targets.Count > 0 ? string.Join(", ", _targets) : "back to " + _host + " with a routing token")
            + $", session {_redirectedSession}");
    }

    // Ends the connection and forgets everything that belonged to it - what the handler was told stays: the picture is
    // replaced when the next desktop is there.
    private async Task LeaveConnectionAsync()
    {
        // First of all: whoever calls in from now on (input) finds no session.
        _active = false;
        foreach (var channel in _channels)
        {
            channel.Send = null;
            try
            {
                channel.Closed();
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                _log?.Invoke("channel " + channel.Name + " failed while closing: " + exception.Message);
            }
        }

        Disconnect();
        if (_writer is { } writer)
        {
            // What is queued (the goodbye) gets a moment to leave; without the stream the writer ends for certain.
            await Task.WhenAny(writer, Task.Delay(500));
            _stream?.Dispose();
            await writer;
        }

        _stream?.Dispose();
        _tcp?.Dispose();
        _stream = null;
        _writer = null;
        _outgoing = NewQueue();

        _selectedProtocol = 0;
        _certificateRefused = false;
        _ioChannel = DefaultIoChannel;
        _channelsById.Clear();
        _channelsOpened = false;
        _licensed = false;
        _shareId = 0;
        _chunkSize = 1600;
        _serverFastPathInput = false;
        _fragmentsLength = 0;
        _fragmentsCode = -1;
        Array.Clear(_pointers);
        EndReason = null;
    }
}
