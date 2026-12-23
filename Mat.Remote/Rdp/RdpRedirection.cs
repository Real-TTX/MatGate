using System.Net;
using System.Text;

namespace Matgate.Display.Rdp;

// "Your session is on another server": the redirection packet of a farm with a connection broker (MS-RDPBCGR
// 2.2.13.1), as it comes over a connection that TLS secures.
internal sealed class RdpRedirection
{
    private const uint HasAddress = 0x0001;
    private const uint HasRoutingToken = 0x0002;
    private const uint HasUserName = 0x0004;
    private const uint HasDomain = 0x0008;
    private const uint HasPassword = 0x0010;
    private const uint InformationOnly = 0x0080;
    private const uint HasFullName = 0x0100;
    private const uint HasShortName = 0x0200;
    private const uint HasAddresses = 0x0800;
    private const uint HasUrl = 0x1000;
    private const uint PasswordIsEncrypted = 0x4000;
    private const uint HasGuid = 0x8000;
    private const uint HasCertificate = 0x10000;

    public uint SessionId { get; private init; }

    // False: the server only lets the client know, the session stays here.
    public bool IsRequired { get; private init; }

    // Where the session is, in the order to try: the addresses (this computer need not know the farm's names), then
    // the names. Empty when only the token leads there.
    public IReadOnlyList<string> Targets { get; private init; } = [];

    // What the other server calls itself: the name its certificate should carry.
    public string? ServerName { get; private init; }

    // For the load balancer or the server that made it: it finds the right server by these bytes when the client
    // connects to the same address again. That is the way when the packet names no address (Targets is empty).
    public byte[]? RoutingToken { get; private init; }

    public string? UserName { get; private init; }

    public string? Domain { get; private init; }

    // What to sign in with at the other server, as it goes into the Client Info message (without the two zero bytes
    // at its end): a password in UTF-16 or something only the farm understands. Null as well where it is sealed for
    // the RDSTLS sign-in, which this client does not have: it signs in with the password it has itself.
    public byte[]? Password { get; private init; }

    // The same, where it is a password a person could have typed.
    public string? PasswordText { get; private init; }

    // Takes the message behind its share control header: two bytes of padding, then the packet.
    public static RdpRedirection Parse(ReadOnlySpan<byte> body)
    {
        var reader = new WireReader(body);
        reader.Skip(2);
        if (reader.U16() != 0x0400)
        {
            throw new RdpProtocolException("a redirection without its mark");
        }

        // The length counts from the mark on.
        var length = reader.U16();
        if (length < 12)
        {
            throw new RdpProtocolException("a redirection of impossible length");
        }

        reader = new WireReader(reader.Bytes(Math.Min(length - 4, reader.Remaining)));
        var session = reader.U32();
        var flags = reader.U32();

        // The fields that are there, in this order.
        var address = Text(Field(ref reader, flags, HasAddress));
        var token = Field(ref reader, flags, HasRoutingToken);
        var user = Text(Field(ref reader, flags, HasUserName));
        var domain = Text(Field(ref reader, flags, HasDomain));
        var password = Field(ref reader, flags, HasPassword);
        var fullName = Text(Field(ref reader, flags, HasFullName));
        var shortName = Text(Field(ref reader, flags, HasShortName));
        Field(ref reader, flags, HasUrl);
        Field(ref reader, flags, HasGuid);
        Field(ref reader, flags, HasCertificate);
        var addresses = Addresses(Field(ref reader, flags, HasAddresses));

        string?[] targets = token is { Length: > 0 } && address is null ? [] : [address, .. addresses, fullName, shortName];
        password = password is { Length: > 2 } && (flags & PasswordIsEncrypted) == 0
            ? password[^2] == 0 && password[^1] == 0 ? password[..^2] : password
            : null;
        return new RdpRedirection
        {
            SessionId = session,
            IsRequired = (flags & InformationOnly) == 0,
            Targets = targets.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Take(8).ToList(),
            ServerName = fullName ?? shortName,
            RoutingToken = token is { Length: > 0 } ? token : null,
            UserName = user,
            Domain = domain,
            Password = password,
            PasswordText = Typed(password),
        };
    }

    // Behind a tunnel this computer reaches one port of one server, so an address in the farm's network leads nowhere
    // (or, worse, to somebody else's server that has the same address here).
    public static bool IsTunnel(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || (IPAddress.TryParse(host, out var address) && IPAddress.IsLoopback(address));

    private static byte[]? Field(ref WireReader reader, uint flags, uint flag)
    {
        if ((flags & flag) == 0)
        {
            return null;
        }

        var length = reader.U32();
        return length <= int.MaxValue ? reader.Bytes((int)length).ToArray() : throw new RdpProtocolException("a redirection field of impossible length");
    }

    private static List<string> Addresses(byte[]? field)
    {
        var addresses = new List<string>();
        if (field is null)
        {
            return addresses;
        }

        var reader = new WireReader(field);
        var count = reader.U32();
        for (var i = 0; i < count && reader.Remaining >= 4; i++)
        {
            var length = reader.U32();
            if (Text(reader.Bytes((int)Math.Min(length, int.MaxValue)).ToArray()) is { } address)
            {
                addresses.Add(address);
            }
        }

        return addresses;
    }

    private static string? Text(byte[]? field)
    {
        var text = field is null ? "" : Encoding.Unicode.GetString(field).TrimEnd('\0').Trim();
        return text.Length > 0 ? text : null;
    }

    // Older servers send a random cookie in the place of the password: it starts with 02 00 00 80 and is no text.
    private static string? Typed(byte[]? password)
    {
        if (password is null || password.Length % 2 != 0)
        {
            return null;
        }

        var text = Encoding.Unicode.GetString(password);
        return text.All(c => !char.IsControl(c) && c != '\uFFFD') ? text : null;
    }
}
