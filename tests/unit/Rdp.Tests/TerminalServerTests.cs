using System.Buffers.Binary;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Matgate.Display.Rdp.Tests;

// Whole connections, from the first byte to an active desktop, against a terminal server made of a few lines on
// 127.0.0.1 (TLS without a sign-in beforehand): with the licence exchange, with a licence that is refused, and with
// a broker that passes the session on - before the desktop is there and after.
public sealed class TerminalServerTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "matgate-rdp-farm-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, true);
        }
    }

    private RdpClient Client(Server server, List<string>? log = null) => new(
        new RdpOptions { Host = "127.0.0.1", Port = server.Port, UserName = "me", LicenseStore = new RdpLicenseStore(_folder) },
        new RedirectionTests.Handler(),
        log is null ? null : log.Add);

    [Fact]
    public async Task A_licence_is_issued_once_and_shown_the_next_time()
    {
        await using var server = new Server(
            async connection =>
            {
                await connection.IssueLicenseAsync();
                await connection.ActivateAsync();
            },
            async connection =>
            {
                Assert.Equal(FarmLicense, await connection.TakeLicenseAsync());
                await connection.LicensingAsync(ValidClient);
                await connection.ActivateAsync();
            });
        for (var i = 0; i < 2; i++)
        {
            await using var client = Client(server);
            await client.ConnectAsync(CancellationToken.None).WaitAsync(Limit);
            Assert.True(client.IsActive);
        }

        await server.Done.WaitAsync(Limit);
    }

    [Fact]
    public async Task A_refused_licence_is_dropped_and_the_connection_made_again_without_it()
    {
        await using var server = new Server(
            async connection =>
            {
                await connection.IssueLicenseAsync();
                await connection.ActivateAsync();
            },
            async connection =>
            {
                await connection.TakeLicenseAsync();
                // ERR_INVALID_CLIENT, ST_TOTAL_ABORT.
                await connection.LicensingAsync([0xFF, 0x03, 0x10, 0x00, 0x08, 0, 0, 0, 0x01, 0, 0, 0, 0x04, 0, 0, 0]);
            },
            async connection =>
            {
                await connection.IssueLicenseAsync();
                await connection.ActivateAsync();
            });
        await using (var first = Client(server))
        {
            await first.ConnectAsync(CancellationToken.None).WaitAsync(Limit);
        }

        await using var second = Client(server);
        await second.ConnectAsync(CancellationToken.None).WaitAsync(Limit);
        Assert.True(second.IsActive);
        await second.DisposeAsync();
        await server.Done.WaitAsync(Limit);
    }

    [Fact]
    public async Task A_refusal_without_a_stored_licence_is_an_error_and_no_second_attempt()
    {
        await using var server = new Server(async connection =>
        {
            await connection.AskForLicenseAsync();
            // ERR_NO_LICENSE_SERVER, ST_TOTAL_ABORT.
            await connection.LicensingAsync([0xFF, 0x03, 0x10, 0x00, 0x06, 0, 0, 0, 0x01, 0, 0, 0, 0x04, 0, 0, 0]);
        });
        await using var client = Client(server);
        var exception = await Assert.ThrowsAsync<RdpException>(() => client.ConnectAsync(CancellationToken.None).WaitAsync(Limit));
        Assert.Contains("licence server", exception.Message);
        await client.DisposeAsync();
        await server.Done.WaitAsync(Limit);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_redirection_before_the_desktop_is_followed_with_its_token(bool licensedBefore)
    {
        var token = "Cookie: msts=3640205228.15629.0000"u8.ToArray();
        await using var server = new Server(
            async connection =>
            {
                Assert.StartsWith("Cookie: mstshash=me\r\n", connection.Token);
                if (licensedBefore)
                {
                    await connection.LicensingAsync(ValidClient);
                }

                await connection.RedirectAsync(RedirectionTests.Packet(7, (0x2, token), (0x4, RedirectionTests.Unicode("me")), (0x8, RedirectionTests.Unicode("FARM"))));
            },
            async connection =>
            {
                Assert.StartsWith("Cookie: msts=3640205228.15629.0000\r\n", connection.Token);
                Assert.Equal((0x0Fu, 7u), connection.Cluster);
                await connection.LicensingAsync(ValidClient);
                await connection.ActivateAsync();
            });
        await using var client = Client(server);
        await client.ConnectAsync(CancellationToken.None).WaitAsync(Limit);
        Assert.True(client.IsActive);
        await client.DisposeAsync();
        await server.Done.WaitAsync(Limit);
    }

    [Fact]
    public async Task A_redirection_in_the_middle_of_a_session_brings_the_desktop_back()
    {
        var again = new TaskCompletionSource();
        await using var server = new Server(
            async connection =>
            {
                await connection.LicensingAsync(ValidClient);
                await connection.ActivateAsync();
                await connection.RedirectAsync(RedirectionTests.Packet(9, (0x2, [1, 2, 3])));
            },
            async connection =>
            {
                Assert.Equal((0x0Fu, 9u), connection.Cluster);
                await connection.LicensingAsync(ValidClient);
                await connection.ActivateAsync();
                again.SetResult();
                // The client's goodbye or its end: the session stays until then.
                await connection.UntilClosedAsync();
            });
        await using var client = Client(server);
        await client.ConnectAsync(CancellationToken.None).WaitAsync(Limit);
        using var stop = new CancellationTokenSource();
        var running = client.RunAsync(stop.Token);
        await again.Task.WaitAsync(Limit);
        for (var i = 0; i < 100 && !client.IsActive; i++)
        {
            await Task.Delay(20);
        }

        Assert.True(client.IsActive);
        Assert.False(running.IsCompleted);
        stop.Cancel();
        await running.WaitAsync(Limit);
        await client.DisposeAsync();
        await server.Done.WaitAsync(Limit);
    }

    [Fact]
    public async Task Servers_that_pass_the_session_in_circles_end_in_an_error()
    {
        var hop = (Connection connection) => connection.RedirectAsync(RedirectionTests.Packet(1, (0x2, [1, 2, 3])));
        await using var server = new Server(Enumerable.Repeat(hop, 6).ToArray());
        await using var client = Client(server);
        var exception = await Assert.ThrowsAsync<RdpException>(() => client.ConnectAsync(CancellationToken.None).WaitAsync(Limit));
        Assert.Contains("one another", exception.Message);
        await client.DisposeAsync();
        await server.Done.WaitAsync(Limit);
    }

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    private static readonly byte[] ValidClient = [0xFF, 0x03, 0x10, 0x00, 0x07, 0, 0, 0, 0x02, 0, 0, 0, 0x04, 0, 0, 0];

    // What stands in for a licence: the client never looks inside.
    private static readonly byte[] FarmLicense = Encoding.ASCII.GetBytes("a licence of the farm");

    // One script per connection, one connection after the other.
    private sealed class Server : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly X509Certificate2 _certificate;
        private readonly RSA _key = RSA.Create(2048);

        public Server(params Func<Connection, Task>[] scripts)
        {
            using var temporary = new CertificateRequest("CN=farm", _key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
                .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            // Windows' TLS wants a key it can find again.
            _certificate = X509CertificateLoader.LoadPkcs12(temporary.Export(X509ContentType.Pfx), null);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            Done = Task.Run(async () =>
            {
                foreach (var script in scripts)
                {
                    using var tcp = await _listener.AcceptTcpClientAsync();
                    await using var connection = new Connection(tcp.GetStream(), _key);
                    await connection.OpenAsync(_certificate);
                    await script(connection);
                    await connection.UntilClosedAsync();
                }
            });
        }

        public int Port { get; }

        // All scripts ran to their end and the clients left; what one of them found wrong is in here.
        public Task Done { get; }

        public async ValueTask DisposeAsync()
        {
            _listener.Stop();
            await Done.ContinueWith(_ => { }, TaskScheduler.Default).WaitAsync(Limit);
            _certificate.Dispose();
            _key.Dispose();
        }
    }

    private sealed class Connection(NetworkStream network, RSA key) : IAsyncDisposable
    {
        private const int User = 1007;
        private const int Io = 1003;
        private SslStream _tls = null!;
        private RdpLicensing.Keys _keys = null!;
        private byte[] _random = [];

        // What the client's first message carried in front of its security protocols.
        public string Token { get; private set; } = "";

        public (uint Flags, uint Session) Cluster { get; private set; }

        public async ValueTask DisposeAsync()
        {
            if (_tls is not null)
            {
                await _tls.DisposeAsync();
            }
        }

        // Everything up to the Client Info: the negotiation (TLS), the MCS connection without virtual channels.
        public async Task OpenAsync(X509Certificate2 certificate)
        {
            var request = await ReadAsync(network);
            Token = Encoding.ASCII.GetString(request, 11, request.Length - 11);
            await network.WriteAsync(new byte[] { 3, 0, 0, 19, 14, 0xD0, 0, 0, 0, 0, 0, 2, 0, 8, 0, 1, 0, 0, 0 });
            _tls = new SslStream(network);
            await _tls.AuthenticateAsServerAsync(certificate);

            var initial = await ReadAsync(_tls);
            var cluster = initial.AsSpan().IndexOf(new byte[] { 0x04, 0xC0, 0x0C, 0x00 });
            Cluster = (BinaryPrimitives.ReadUInt32LittleEndian(initial.AsSpan(cluster + 4)), BinaryPrimitives.ReadUInt32LittleEndian(initial.AsSpan(cluster + 8)));

            // The recorded answer of the specification up to its blocks, then: the I/O channel, no others; no encryption.
            var blocks = new WireWriter().U16(0x0C03).U16(8).U16(Io).U16(0).U16(0x0C02).U16(12).U32(0).U32(0);
            var response = new WireWriter()
                .Bytes(SpecificationExamples.ConnectResponse.AsSpan(12, 34)).U8(0x04).U8(0x82).U16Be(23 + blocks.Length)
                .Bytes(SpecificationExamples.ConnectResponse.AsSpan(0x32, 21)).U16Be(blocks.Length | 0x8000).Bytes(blocks.Span);
            await SendAsync(new WireWriter().U8(0x7F).U8(0x66).U8(0x82).U16Be(response.Length).Bytes(response.Span).ToArray());

            await ReadAsync(_tls);
            await ReadAsync(_tls);
            await SendAsync([0x2E, 0, 0, User - 1001]);
            for (var i = 0; i < 2; i++)
            {
                var join = await ReadAsync(_tls);
                await SendAsync([0x3E, 0, join[8], join[9], join[10], join[11], join[10], join[11]]);
            }

            Assert.Equal(0x40, (await ReadDataAsync())[0]);
        }

        public Task LicensingAsync(byte[] message) => SendDataAsync([0x80, 0, 0, 0, .. message]);

        // The license request with a certificate in Microsoft's own format; returns the client's answer.
        public async Task<byte[]> AskForLicenseAsync()
        {
            var parameters = key.ExportParameters(false);
            var modulus = parameters.Modulus!.Reverse().ToArray();
            var blob = new WireWriter().U32(0x31415352).U32(264).U32(2048).U32(255).U32(65537).Bytes(modulus).Zero(8);
            var certificate = new WireWriter().U32(1).U32(1).U32(1).U16(6).U16(blob.Length).Bytes(blob.Span).U16(8).U16(72).Zero(72);
            _random = RandomNumberGenerator.GetBytes(32);
            var company = RedirectionTests.Unicode("Microsoft Corporation");
            var product = RedirectionTests.Unicode("A02");
            var body = new WireWriter().Bytes(_random).U32(0x000A0000)
                .U32((uint)company.Length).Bytes(company).U32((uint)product.Length).Bytes(product)
                .U16(0x000D).U16(4).U32(1).U16(3).U16(certificate.Length).Bytes(certificate.Span)
                .U32(1).U16(0x000E).U16(14).Bytes("microsoft.com\0"u8);
            await LicensingAsync(Message(1, body));

            var answer = await ReadDataAsync();
            Assert.Equal([0x80, 0, 0, 0], answer[..4]);
            answer = answer[4..];
            // The sealed secret, opened with the private key: bare RSA on little-endian numbers.
            var secret = BigInteger.ModPow(
                new BigInteger(answer.AsSpan(48, 256), true),
                new BigInteger(key.ExportParameters(true).D, true, true),
                new BigInteger(parameters.Modulus!, true, true)).ToByteArray(true);
            Array.Resize(ref secret, 48);
            _keys = RdpLicensing.Keys.Derive(secret, answer.AsSpan(12, 32), _random);
            return answer;
        }

        public async Task IssueLicenseAsync()
        {
            Assert.Equal(0x13, (await AskForLicenseAsync())[0]);
            byte[] challenge = [1, 2, 3, 4, 5, 6, 7, 8];
            await LicensingAsync(Message(2, new WireWriter().U32(0).U16(9).U16(8).Bytes(_keys.Crypt(challenge)).Bytes(_keys.Mac(challenge))));
            var response = await ReadDataAsync();
            Assert.Equal(0x15, response[4]);
            Assert.Equal(challenge, _keys.Crypt(response.AsSpan(12, 16))[8..]);

            var company = RedirectionTests.Unicode("Microsoft Corporation");
            var product = RedirectionTests.Unicode("A02");
            var info = new WireWriter().U32(0x000A0000).U32(14).Bytes("microsoft.com\0"u8)
                .U32((uint)company.Length).Bytes(company).U32((uint)product.Length).Bytes(product)
                .U32((uint)FarmLicense.Length).Bytes(FarmLicense).ToArray();
            await LicensingAsync(Message(3, new WireWriter().U16(9).U16(info.Length).Bytes(_keys.Crypt(info)).Bytes(_keys.Mac(info))));
        }

        // Asks for a licence and returns the one the client shows.
        public async Task<byte[]> TakeLicenseAsync()
        {
            var answer = await AskForLicenseAsync();
            Assert.Equal(0x12, answer[0]);
            var at = 44 + 4 + 264;
            return answer[(at + 4)..(at + 4 + BinaryPrimitives.ReadUInt16LittleEndian(answer.AsSpan(at + 2)))];
        }

        public Task RedirectAsync(byte[] packet) =>
            SendDataAsync(new WireWriter().U16(packet.Length + 6).U16(0x000A).U16(1002).Bytes(packet).ToArray());

        // Demand Active with a desktop of 800 by 600, then the font map.
        public async Task ActivateAsync()
        {
            var bitmap = new WireWriter().U16(2).U16(28).U16(32).U16(1).U16(1).U16(1).U16(800).U16(600).Zero(12);
            var demand = new WireWriter().U32(0x000103EA).U16(4).U16(bitmap.Length + 4).Bytes("RDP\0"u8).U16(1).U16(0).Bytes(bitmap.Span).U32(0);
            await SendDataAsync(new WireWriter().U16(demand.Length + 6).U16(0x0011).U16(1002).Bytes(demand.Span).ToArray());
            // Confirm Active, Synchronize, Control twice, Font List.
            for (var i = 0; i < 5; i++)
            {
                await ReadDataAsync();
            }

            await SendDataAsync(new WireWriter().U16(26).U16(0x0017).U16(1002).U32(0x000103EA).U8(0).U8(1).U16(12).U8(0x28).U8(0).U16(0).Zero(8).ToArray());
        }

        public async Task UntilClosedAsync()
        {
            try
            {
                var buffer = new byte[4096];
                while (await _tls.ReadAsync(buffer) > 0)
                {
                }
            }
            catch (IOException)
            {
            }
        }

        private static byte[] Message(byte type, WireWriter body) =>
            new WireWriter().U8(type).U8(3).U16(body.Length + 4).Bytes(body.Span).ToArray();

        private static async Task<byte[]> ReadAsync(Stream stream)
        {
            var header = new byte[4];
            await stream.ReadExactlyAsync(header);
            var message = new byte[BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2))];
            header.CopyTo(message, 0);
            await stream.ReadExactlyAsync(message.AsMemory(4));
            return message;
        }

        // The content of a Send Data Request of the client.
        private async Task<byte[]> ReadDataAsync()
        {
            var message = await ReadAsync(_tls);
            Assert.Equal(0x64, message[7]);
            return message[((message[13] & 0x80) != 0 ? 15 : 14)..];
        }

        private async Task SendAsync(byte[] pdu)
        {
            await _tls.WriteAsync(new WireWriter().U8(3).U8(0).U16Be(pdu.Length + 7).U8(2).U8(0xF0).U8(0x80).Bytes(pdu).ToArray());
        }

        private Task SendDataAsync(byte[] data) =>
            SendAsync(new WireWriter().U8(0x68).U16Be(1).U16Be(Io).U8(0x70).U16Be(data.Length | 0x8000).Bytes(data).ToArray());
    }
}
