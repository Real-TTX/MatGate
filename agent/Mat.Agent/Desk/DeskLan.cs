using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using Mat.Remote.Contracts.Desk;

namespace Matgate.Agent.Desk;

// The direct connection of a desk session in the local network (step 15, Mat.Remote.Contracts/Desk/DeskLan.cs has the protocol): both the host (ScreenPlugin) and
// the viewer (ThixDesk) use these classes. DeskLanListener listens on a free port of all IPv4 interfaces with a certificate made for this one session and takes the
// first connection that brings its token; DeskLanDial reaches the other end's listener, pinning its certificate; DeskLan.ConnectAsync does both at once and keeps
// whichever stands first. DeskLanConnection carries AgentWire messages, each behind a 4-byte big-endian length.
public static class DeskLan
{
    // The addresses of this machine in the local network (DeskLanAddresses.IsLocal), of interfaces that are up; at most DeskLanLimits.MaxAddresses, wired ones first.
    public static IReadOnlyList<string> LocalAddresses()
    {
        var found = new List<(string Address, int Rank)>();
        try
        {
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up || adapter.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                var rank = adapter.NetworkInterfaceType switch
                {
                    NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT or NetworkInterfaceType.FastEthernetFx => 0,
                    NetworkInterfaceType.Wireless80211 => 1,
                    _ => 2,
                };
                foreach (var unicast in adapter.GetIPProperties().UnicastAddresses)
                {
                    if (DeskLanAddresses.IsLocal(unicast.Address))
                    {
                        found.Add((unicast.Address.ToString(), rank));
                    }
                }
            }
        }
        catch (NetworkInformationException)
        {
        }

        return found.OrderBy(entry => entry.Rank).Select(entry => entry.Address).Distinct().Take(DeskLanLimits.MaxAddresses).ToList();
    }

    // A fresh token: 32 random bytes, base64url (43 characters).
    public static string NewToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    // Listen (mine, may be null) and dial (theirs, may be null) at the same time; the first connection of this session that stands wins, the rest is closed. Null when
    // none stood within DeskLanLimits.ConnectTime (or the token was cancelled).
    public static async Task<DeskLanConnection?> ConnectAsync(DeskLanListener? mine, DeskLanEndpoint? theirs, string session, CancellationToken cancellationToken, TimeSpan? within = null)
    {
        if (mine is null && theirs is null)
        {
            return null;
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(within ?? DeskLanLimits.ConnectTime);
        var attempts = new List<Task<DeskLanConnection?>>();
        if (mine is not null)
        {
            attempts.Add(mine.AcceptAsync(session, limit.Token));
        }

        if (theirs is not null)
        {
            attempts.Add(DialAsync(theirs, session, limit.Token));
        }

        DeskLanConnection? winner = null;
        while (attempts.Count > 0)
        {
            var done = await Task.WhenAny(attempts);
            attempts.Remove(done);
            var connection = await Quietly(done);
            if (connection is null)
            {
                continue;
            }

            if (winner is null)
            {
                winner = connection;
                limit.Cancel();
            }
            else
            {
                connection.Dispose();
            }
        }

        return winner;
    }

    // Reach a listener: every address at once, each within DeskLanLimits.DialTime, its certificate pinned; the first that welcomes this session wins.
    public static async Task<DeskLanConnection?> DialAsync(DeskLanEndpoint theirs, string session, CancellationToken cancellationToken)
    {
        if (theirs.Problem() is not null)
        {
            return null;
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var attempts = theirs.Addresses.Select(address => DialOneAsync(IPAddress.Parse(address), theirs, session, stop.Token)).ToList();
        DeskLanConnection? winner = null;
        while (attempts.Count > 0)
        {
            var done = await Task.WhenAny(attempts);
            attempts.Remove(done);
            var connection = await Quietly(done);
            if (connection is null)
            {
                continue;
            }

            if (winner is null)
            {
                winner = connection;
                stop.Cancel();
            }
            else
            {
                connection.Dispose();
            }
        }

        return winner;
    }

    private static async Task<DeskLanConnection?> DialOneAsync(IPAddress address, DeskLanEndpoint theirs, string session, CancellationToken cancellationToken)
    {
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        attempt.CancelAfter(DeskLanLimits.DialTime);
        var client = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
        SslStream? tls = null;
        try
        {
            await client.ConnectAsync(address, theirs.Port, attempt.Token);
            Tune(client.Client);
            tls = new SslStream(client.GetStream(), leaveInnerStreamOpen: false, (_, certificate, _, _) => certificate is not null && Fingerprint(certificate) == theirs.Certificate.ToLowerInvariant());
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = "matgate-lan",
                EnabledSslProtocols = SslProtocols.Tls13 | SslProtocols.Tls12,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
            }, attempt.Token);
            var connection = new DeskLanConnection(client, tls, address.ToString());
            await connection.SendAsync(new AgentFrame { Kind = "evt", Op = DeskLanOps.Hello, Data = new JsonObject { ["session"] = session, ["token"] = theirs.Token } }, attempt.Token);
            var welcome = await connection.ReceiveAsync(attempt.Token);
            if (welcome?.Op != DeskLanOps.Welcome || welcome.Text("session") != session)
            {
                connection.Dispose();
                return null;
            }

            return connection;
        }
        catch (Exception exception) when (exception is SocketException or IOException or AuthenticationException or OperationCanceledException or InvalidDataException or System.Text.Json.JsonException or ObjectDisposedException)
        {
            tls?.Dispose();
            client.Dispose();
            return null;
        }
    }

    // SHA-256 of a certificate's DER bytes, lower-case hex: what DeskLanEndpoint.Certificate carries.
    public static string Fingerprint(X509Certificate certificate) => Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData())).ToLowerInvariant();

    // Big socket buffers: a picture of PyroWave is hundreds of kilobytes, sent at once.
    internal static void Tune(Socket socket)
    {
        socket.NoDelay = true;
        socket.SendBufferSize = 4 * 1024 * 1024;
        socket.ReceiveBufferSize = 4 * 1024 * 1024;
    }

    private static async Task<DeskLanConnection?> Quietly(Task<DeskLanConnection?> task)
    {
        try
        {
            return await task;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return null;
        }
    }
}

// One end that listens, for one session: a free port on all IPv4 interfaces, a certificate made now (ECDSA P-256, valid one day, never stored), a token. Endpoint is
// what the other end gets over the server; null when this machine has no address in the local network.
public sealed class DeskLanListener : IDisposable
{
    private readonly TcpListener _listener;
    private readonly X509Certificate2 _certificate;
    private readonly byte[] _token;
    private int _disposed;

    private DeskLanListener(TcpListener listener, X509Certificate2 certificate, string token, IReadOnlyList<string> addresses)
    {
        _listener = listener;
        _certificate = certificate;
        _token = System.Text.Encoding.ASCII.GetBytes(token);
        Endpoint = new DeskLanEndpoint(addresses, ((IPEndPoint)listener.LocalEndpoint).Port, token, DeskLan.Fingerprint(certificate));
    }

    public DeskLanEndpoint Endpoint { get; }

    // Null when there is no address to offer, or the port could not be opened. addresses: for tests (127.0.0.1 is not "local network" - the endpoint is then built
    // without the check), otherwise DeskLan.LocalAddresses().
    public static DeskLanListener? Open(IReadOnlyList<string>? addresses = null, IPAddress? bind = null)
    {
        var offered = addresses ?? DeskLan.LocalAddresses();
        if (offered.Count == 0)
        {
            return null;
        }

        TcpListener? listener = null;
        try
        {
            listener = new TcpListener(bind ?? IPAddress.Any, 0);
            listener.Server.ExclusiveAddressUse = true;
            listener.Start(4);
            return new DeskLanListener(listener, MakeCertificate(), DeskLan.NewToken(), offered);
        }
        catch (Exception exception) when (exception is SocketException or CryptographicException or PlatformNotSupportedException)
        {
            listener?.Stop();
            return null;
        }
    }

    // The first connection that is TLS, says hello for this session and brings the token. Anything else is closed and the next one is awaited, until cancelled (null).
    public async Task<DeskLanConnection?> AcceptAsync(string session, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested && Volatile.Read(ref _disposed) == 0)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(cancellationToken);
            }
            catch (Exception exception) when (exception is OperationCanceledException or SocketException or ObjectDisposedException or InvalidOperationException)
            {
                return null;
            }

            var connection = await GreetAsync(client, session, cancellationToken);
            if (connection is not null)
            {
                return connection;
            }
        }

        return null;
    }

    private async Task<DeskLanConnection?> GreetAsync(TcpClient client, string session, CancellationToken cancellationToken)
    {
        using var greeting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        greeting.CancelAfter(DeskLanLimits.DialTime);
        SslStream? tls = null;
        try
        {
            DeskLan.Tune(client.Client);
            tls = new SslStream(client.GetStream(), leaveInnerStreamOpen: false);
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate = _certificate,
                EnabledSslProtocols = SslProtocols.Tls13 | SslProtocols.Tls12,
                ClientCertificateRequired = false,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
            }, greeting.Token);
            var remote = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "";
            var connection = new DeskLanConnection(client, tls, remote, maxMessage: 4096);
            var hello = await connection.ReceiveAsync(greeting.Token);
            var token = hello?.Text("token");
            if (hello?.Op != DeskLanOps.Hello || hello.Text("session") != session || token is null
                || !CryptographicOperations.FixedTimeEquals(System.Text.Encoding.ASCII.GetBytes(token), _token))
            {
                connection.Dispose();
                return null;
            }

            await connection.SendAsync(new AgentFrame { Kind = "evt", Op = DeskLanOps.Welcome, Data = new JsonObject { ["session"] = session } }, greeting.Token);
            connection.AllowLargeMessages();
            return connection;
        }
        catch (Exception exception) when (exception is SocketException or IOException or AuthenticationException or OperationCanceledException or InvalidDataException or System.Text.Json.JsonException or ObjectDisposedException)
        {
            tls?.Dispose();
            client.Dispose();
            return null;
        }
    }

    private static X509Certificate2 MakeCertificate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=matgate-lan", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], critical: false));
        var now = DateTimeOffset.UtcNow;
        using var made = request.CreateSelfSigned(now.AddMinutes(-5), now.AddDays(1));
        // TLS on Windows (SChannel) needs the key in a key container, not an ephemeral one: a PKCS#12 round trip puts it into one of the process's user, which is
        // removed again when the certificate is disposed (no PersistKeySet).
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null, X509KeyStorageFlags.DefaultKeySet);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        _listener.Stop();
        _certificate.Dispose();
    }
}

// The direct connection itself: AgentWire messages behind a 4-byte big-endian length, one writer at a time. Disposing closes it; ReceiveAsync then answers null.
public sealed class DeskLanConnection : IDisposable
{
    private readonly TcpClient _client;
    private readonly SslStream _stream;
    private readonly SemaphoreSlim _writing = new(1, 1);
    private readonly byte[] _length = new byte[4];
    private int _maxMessage;
    private int _disposed;

    internal DeskLanConnection(TcpClient client, SslStream stream, string remote, int maxMessage = DeskLanLimits.MaxMessageBytes)
    {
        _client = client;
        _stream = stream;
        _maxMessage = maxMessage;
        Remote = remote;
    }

    // The address of the other end (for the statistics and the log).
    public string Remote { get; }

    public bool IsOpen => Volatile.Read(ref _disposed) == 0;

    // Until the other end proved itself a message is small (the hello); then pictures may come.
    internal void AllowLargeMessages() => _maxMessage = DeskLanLimits.MaxMessageBytes;

    public async Task SendAsync(AgentFrame frame, CancellationToken cancellationToken = default)
    {
        var message = AgentWire.Encode(frame);
        if (message.Length > DeskLanLimits.MaxMessageBytes)
        {
            throw new InvalidDataException("The message is too large for the direct connection.");
        }

        var length = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, message.Length);
        await _writing.WaitAsync(cancellationToken);
        try
        {
            await _stream.WriteAsync(length, cancellationToken);
            await _stream.WriteAsync(message, cancellationToken);
            await _stream.FlushAsync(cancellationToken);
        }
        finally
        {
            _writing.Release();
        }
    }

    // The next message; null when the other end closed. A broken stream throws (IOException, InvalidDataException).
    public async Task<AgentFrame?> ReceiveAsync(CancellationToken cancellationToken = default)
    {
        if (!await FillAsync(_length, cancellationToken))
        {
            return null;
        }

        var size = BinaryPrimitives.ReadInt32BigEndian(_length);
        if (size < 6 || size > _maxMessage)
        {
            throw new InvalidDataException("The direct connection sent a message of a size it must not.");
        }

        var message = new byte[size];
        if (!await FillAsync(message, cancellationToken))
        {
            throw new IOException("The direct connection ended inside a message.");
        }

        return AgentWire.Decode(message);
    }

    private async Task<bool> FillAsync(byte[] buffer, CancellationToken cancellationToken)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            var count = await _stream.ReadAsync(buffer.AsMemory(read), cancellationToken);
            if (count == 0)
            {
                if (read == 0)
                {
                    return false;
                }

                throw new IOException("The direct connection ended inside a message.");
            }

            read += count;
        }

        return true;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        try
        {
            _stream.Dispose();
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
        }

        _client.Dispose();
    }
}
