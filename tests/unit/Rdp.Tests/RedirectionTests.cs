using System.Buffers.Binary;
using System.Text;

namespace Matgate.Display.Rdp.Tests;

// Farms with a connection broker (MS-RDPBCGR 2.2.13): what the redirection says, and what the client makes of it for
// the connection to the other server.
public sealed class RedirectionTests
{
    // The recorded message (4.6) behind its headers: TPKT, X.224, MCS (15 bytes) and the share control header (6).
    private static RdpRedirection Recorded() => RdpRedirection.Parse(SpecificationExamples.Redirection.AsSpan(21));

    private static RdpClient Client(string host = "farm.example", string password = "secret") =>
        new(new RdpOptions { Host = host, UserName = "me", Password = password, Domain = "HERE" }, new Handler());

    [Fact]
    public void The_recorded_redirection_is_read()
    {
        var redirection = Recorded();
        Assert.True(redirection.IsRequired);
        Assert.Equal(2u, redirection.SessionId);
        Assert.Equal("administrator", redirection.UserName);
        Assert.Equal("TS-STRESS1", redirection.Domain);
        Assert.Equal("jiazou-test2.ts-stress1.nttest.microsoft.com", redirection.ServerName);
        Assert.Equal(
            ["2001:4898:2b:2:9de7:4569:fb39:ef29", "157.59.240.144", "jiazou-test2.ts-stress1.nttest.microsoft.com", "JIAZOU-TEST2"],
            redirection.Targets);
        Assert.Null(redirection.RoutingToken);

        // 0x78 bytes with the two zero bytes at the end; a cookie, not a password.
        Assert.Equal(0x76, redirection.Password!.Length);
        Assert.Equal([0x02, 0x00, 0x00, 0x80, 0x44, 0x53, 0x48, 0x4C], redirection.Password[..8]);
        Assert.Null(redirection.PasswordText);
    }

    [Fact]
    public void The_next_connection_asks_for_the_session_and_signs_in_with_what_the_farm_gave()
    {
        var client = Client();
        // REDIRECTION_SUPPORTED, version 4 - and no session yet.
        Assert.Equal((0x0Du, 0u), Cluster(client));

        client.Follow(Recorded());
        Assert.Equal((0x0Fu, 2u), Cluster(client));

        var info = client.ClientInfo();
        int Length(int at) => BinaryPrimitives.ReadUInt16LittleEndian(info.AsSpan(at));
        Assert.Equal((20, 26, 0x76), (Length(12), Length(14), Length(16)));
        Assert.Equal("TS-STRESS1\0administrator\0", Encoding.Unicode.GetString(info, 22, 50));
        Assert.Equal([.. Recorded().Password!, 0, 0], info[72..(72 + 0x78)]);
    }

    [Fact]
    public void A_routing_token_leads_back_to_the_same_address()
    {
        var token = "Cookie: msts=3640205228.15629.0000\r\n"u8.ToArray();
        var redirection = RdpRedirection.Parse(Packet(3, (0x2, token), (0x100, Unicode("ts2.example"))));
        Assert.Empty(redirection.Targets);
        Assert.Equal(token, redirection.RoutingToken);

        // The specification: the token counts only when there is no address.
        var both = RdpRedirection.Parse(Packet(3, (0x1, Unicode("10.0.0.2")), (0x2, token)));
        Assert.Equal(["10.0.0.2"], both.Targets);
    }

    [Fact]
    public void A_password_in_plain_text_is_known_as_one_and_a_sealed_one_is_left_alone()
    {
        var plain = RdpRedirection.Parse(Packet(1, (0x1, Unicode("10.0.0.2")), (0x10, Unicode("pässword"))));
        Assert.Equal("pässword", plain.PasswordText);
        Assert.Equal(Encoding.Unicode.GetBytes("pässword"), plain.Password);

        // LB_PASSWORD_IS_PK_ENCRYPTED: for the RDSTLS sign-in only.
        var sealedPassword = RdpRedirection.Parse(Packet(1, 0x4000, (0x1, Unicode("10.0.0.2")), (0x10, Unicode("x"))));
        Assert.Null(sealedPassword.Password);
        Assert.Null(sealedPassword.PasswordText);
    }

    [Fact]
    public void Information_only_is_no_redirection()
    {
        Assert.False(RdpRedirection.Parse(Packet(1, 0x80, (0x1, Unicode("10.0.0.2")))).IsRequired);
    }

    [Fact]
    public void Behind_a_tunnel_only_a_token_can_be_followed()
    {
        var address = RdpRedirection.Parse(Packet(1, (0x1, Unicode("10.0.0.2")), (0x100, Unicode("ts2.example"))));
        var exception = Assert.Throws<RdpException>(() => Client("127.0.0.1").Follow(address));
        Assert.Contains("ts2.example", exception.Message);

        Client("127.0.0.1").Follow(RdpRedirection.Parse(Packet(1, (0x1, Unicode("10.0.0.2")), (0x2, [1, 2, 3]))));
    }

    [Fact]
    public void A_redirection_cut_short_ends_in_a_clean_error()
    {
        var body = SpecificationExamples.Redirection[21..];
        // Without the eight bytes of padding and the one behind them.
        for (var length = 0; length < body.Length - 9; length++)
        {
            Assert.Throws<RdpProtocolException>(() => RdpRedirection.Parse(body.AsSpan(0, length)));
        }
    }

    internal static byte[] Unicode(string text) => Encoding.Unicode.GetBytes(text + "\0");

    internal static byte[] Packet(uint session, params (uint Flag, byte[] Data)[] fields) => Packet(session, 0, fields);

    // Two bytes of padding and the packet, its fields in the order they are given.
    internal static byte[] Packet(uint session, uint flags, params (uint Flag, byte[] Data)[] fields)
    {
        var content = new WireWriter();
        foreach (var (flag, data) in fields)
        {
            flags |= flag;
            content.U32((uint)data.Length).Bytes(data);
        }

        return new WireWriter().U16(0).U16(0x0400).U16(content.Length + 12).U32(session).U32(flags).Bytes(content.Span).ToArray();
    }

    private static (uint Flags, uint Session) Cluster(RdpClient client)
    {
        var data = client.ClientData();
        for (var at = 0; at + 4 <= data.Length; at += BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at + 2)))
        {
            if (BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at)) == 0xC004)
            {
                return (BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at + 4)), BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at + 8)));
            }
        }

        throw new Xunit.Sdk.XunitException("The client data has no cluster block.");
    }

    internal sealed class Handler : IRdpHandler
    {
        public void Updated(int x, int y, int width, int height)
        {
        }

        public void Resized(int width, int height)
        {
        }

        public void Cursor(int hotX, int hotY, int width, int height, ReadOnlySpan<byte> rgba)
        {
        }

        public void CursorHidden()
        {
        }

        public void CursorDefault()
        {
        }
    }
}
