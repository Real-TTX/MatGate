using System.Formats.Asn1;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Matgate.Display.Rdp.Security;

namespace Matgate.Display.Rdp;

// The licence exchange of one connection to a terminal server (MS-RDPELE), as a state machine over bytes:
//
//   server  License Request       its random, the product, its certificate
//   client  New License Request   or, with a licence from an earlier connection, License Information
//   server  Platform Challenge                                  \  left out by a server that is content already:
//   client  Platform Challenge Response                          | licences per user, or a server without a licence
//   server  New License / Upgrade License, which is stored      /  server in its grace period
//
// or at any point the message "valid client", which ends the exchange without a licence. Servers for
// administration (every Windows that is no terminal server) send nothing but that message.
//
// The exchange has its own encryption, on top of the connection's: the keys follow from the two randoms and a
// secret sealed with the key in the server's certificate. That certificate proves nothing - the connection's
// TLS does - so it is only read for its key. It is not even one .NET would take: its key carries the
// algorithm name "shaWithRSASignature", so the few fields needed are read here.
internal sealed class RdpLicensing
{
    private const byte LicenseRequest = 0x01;
    private const byte PlatformChallenge = 0x02;
    private const byte NewLicense = 0x03;
    private const byte UpgradeLicense = 0x04;
    private const byte LicenseInfo = 0x12;
    private const byte NewLicenseRequest = 0x13;
    private const byte PlatformChallengeResponse = 0x15;
    private const byte ErrorAlert = 0xFF;

    private const int DataBlob = 0x0001;
    private const int RandomBlob = 0x0002;
    private const int EncryptedDataBlob = 0x0009;
    private const int UserNameBlob = 0x000F;
    private const int MachineNameBlob = 0x0010;

    private const uint StatusValidClient = 0x07;
    private const uint NoTransition = 2;

    // "Windows, by Microsoft", as in the examples of the specification: there is no value for anybody else, and
    // licence servers know what to do with this one.
    internal const uint PlatformId = 0x04010000;

    private readonly RdpLicenseStore _store;
    private readonly string _userName;
    private readonly string _machineName;
    private readonly Action<string>? _log;
    private Keys? _keys;
    private string _issuer = "";
    private Product? _product;

    public RdpLicensing(RdpLicenseStore store, string userName, string machineName, Action<string>? log = null)
    {
        _store = store;
        _machineName = machineName.Length > 0 ? machineName : "Matgate";
        // The server's own sign-in screen comes after this: there may be no name yet.
        _userName = userName.Length > 0 ? userName : _machineName;
        _log = log;
    }

    // For the examples of the specification: the client's random and the secret, 32 and 48 bytes.
    internal byte[]? FixedRandom { get; init; }

    internal byte[]? FixedSecret { get; init; }

    public bool IsComplete { get; private set; }

    // A licence from the store went to the server. When the connection fails before the exchange is complete, it is
    // the first suspect.
    public bool HasPresented { get; private set; }

    // Forgets the licence that was presented; the next connection asks for a new one.
    public void ForgetPresented()
    {
        if (HasPresented && _product is { } product)
        {
            _store.Remove(_issuer, product.Company, product.Id);
        }
    }

    // Takes one licensing message of the server (from its preamble on) and returns the answer, or null when there is
    // none. Throws RdpException when the server refuses, RdpProtocolException when the message makes no sense.
    public byte[]? Receive(ReadOnlySpan<byte> message)
    {
        var reader = new WireReader(message);
        var type = reader.U8();
        // The version and the length; the message ends where the data unit does.
        reader.Skip(3);
        switch (type)
        {
            case LicenseRequest:
                return AnswerRequest(ref reader);
            case PlatformChallenge:
                return AnswerChallenge(ref reader);
            case NewLicense or UpgradeLicense:
                TakeLicense(ref reader);
                IsComplete = true;
                return null;
            case ErrorAlert:
                var code = reader.U32();
                // Some servers leave out what follows the code.
                var transition = reader.Remaining >= 4 ? reader.U32() : 0;
                if (code == StatusValidClient || transition == NoTransition)
                {
                    IsComplete = true;
                    return null;
                }

                throw new RdpException(Describe(code));
            default:
                throw new RdpProtocolException("a licensing message of unknown kind " + type);
        }
    }

    private byte[] AnswerRequest(ref WireReader reader)
    {
        var serverRandom = reader.Bytes(32).ToArray();
        var version = reader.U32();
        var company = Unicode(reader.Bytes(Length(ref reader)));
        var productId = Unicode(reader.Bytes(Length(ref reader)));
        // The key exchange algorithms: there is only the one.
        Blob(ref reader);
        var certificate = Blob(ref reader);
        // What is left is the list of issuers. Microsoft's servers always name "microsoft.com": no help in telling
        // licence servers apart, so the store goes by the key of the licence server instead.
        if (certificate.IsEmpty)
        {
            throw new RdpException("The RDP server sent no certificate for the licence exchange.");
        }

        var (key, issuer) = ReadCertificate(certificate);
        _issuer = issuer;
        _product = new Product(version, company, productId);

        var clientRandom = FixedRandom ?? RandomNumberGenerator.GetBytes(32);
        var secret = FixedSecret?.ToArray() ?? RandomNumberGenerator.GetBytes(48);
        _keys = Keys.Derive(secret, clientRandom, serverRandom);

        var license = _store.Find(issuer, company, productId, version);
        HasPresented = license is not null;
        _log?.Invoke($"the server asks for a licence ({productId}, version {version >> 16}.{version & 0xFFFF}); "
            + (license is null ? "asking for a new one" : "showing the one from an earlier connection"));

        var body = new WireWriter(512);
        body.U32(1).U32(PlatformId).Bytes(clientRandom);
        Blob(body, RandomBlob, key.Encrypt(secret));
        CryptographicOperations.ZeroMemory(secret);
        if (license is null)
        {
            Blob(body, UserNameBlob, Ansi(_userName));
            Blob(body, MachineNameBlob, Ansi(_machineName));
            return Message(NewLicenseRequest, body);
        }

        var hardware = HardwareId();
        Blob(body, DataBlob, license);
        Blob(body, EncryptedDataBlob, _keys.Crypt(hardware));
        body.Bytes(_keys.Mac(hardware));
        return Message(LicenseInfo, body);
    }

    private byte[] AnswerChallenge(ref WireReader reader)
    {
        var keys = _keys ?? throw new RdpProtocolException("a licence challenge without a request before it");
        reader.U32();
        var challenge = keys.Crypt(Blob(ref reader));
        Verify(keys, challenge, reader.Bytes(16));

        // Version 1.0, a Windows client, one that takes licences with their whole chain of certificates.
        var response = new WireWriter(challenge.Length + 8);
        response.U16(0x0100).U16(0x0100).U16(0x0003).U16(challenge.Length).Bytes(challenge);
        var hardware = HardwareId();

        var body = new WireWriter(128);
        Blob(body, EncryptedDataBlob, keys.Crypt(response.Span));
        Blob(body, EncryptedDataBlob, keys.Crypt(hardware));
        body.Bytes(keys.Mac([.. response.Span, .. hardware]));
        return Message(PlatformChallengeResponse, body);
    }

    private void TakeLicense(ref WireReader reader)
    {
        var keys = _keys ?? throw new RdpProtocolException("a licence without a request before it");
        var info = keys.Crypt(Blob(ref reader));
        Verify(keys, info, reader.Bytes(16));
        try
        {
            var fields = new WireReader(info);
            var version = fields.U32();
            fields.Skip(Length(ref fields));
            var company = Unicode(fields.Bytes(Length(ref fields)));
            var productId = Unicode(fields.Bytes(Length(ref fields)));
            var license = fields.Bytes(Length(ref fields));
            _store.Save(_issuer, company, productId, version, license);
            _log?.Invoke($"the server issued a licence ({productId}, version {version >> 16}.{version & 0xFFFF}, {license.Length} bytes)");
        }
        catch (RdpProtocolException exception)
        {
            // The server is content either way; without the licence the next connection asks for one again.
            _log?.Invoke("the licence from the server could not be read: " + exception.Message);
        }
    }

    private static void Verify(Keys keys, ReadOnlySpan<byte> data, ReadOnlySpan<byte> mac)
    {
        if (!CryptographicOperations.FixedTimeEquals(keys.Mac(data), mac))
        {
            throw new RdpProtocolException("a licensing message with a wrong checksum");
        }
    }

    // What the licence server knows this client by: the platform and 16 bytes that stay the same.
    private byte[] HardwareId() => new WireWriter(20).U32(PlatformId).Bytes(_store.DeviceId()).ToArray();

    // ---- the server's certificate --------------------------------------------------------------------------

    // The key to seal the secret with, and a name for whoever issues the licences: the hash of the licence server's
    // key where the server shows a chain of certificates (that key stays when its certificate is renewed),
    // otherwise of the server's own.
    internal static (PublicKey Key, string Issuer) ReadCertificate(ReadOnlySpan<byte> data)
    {
        var reader = new WireReader(data);
        // The top bit only says that the certificate is a temporary one.
        switch (reader.U32() & 0x7FFFFFFF)
        {
            case 1:
                // Microsoft's own format: two algorithm numbers, then the key as a blob.
                reader.Skip(8);
                var own = PublicKey.FromBlob(Blob(ref reader));
                return (own, own.Hash());
            case 2:
                // The root first, the terminal server's own certificate last, the licence server's right before it.
                var count = reader.U32();
                if (count is < 1 or > 200)
                {
                    throw new RdpProtocolException("a chain of " + count + " certificates");
                }

                var issuer = ReadOnlySpan<byte>.Empty;
                var leaf = ReadOnlySpan<byte>.Empty;
                for (var i = 0; i < count; i++)
                {
                    issuer = leaf;
                    leaf = reader.Bytes(Length(ref reader));
                }

                var key = PublicKey.FromCertificate(leaf);
                return (key, issuer.IsEmpty ? key.Hash() : PublicKey.FromCertificate(issuer).Hash());
            default:
                throw new RdpProtocolException("a licence certificate of unknown kind");
        }
    }

    internal sealed record PublicKey(BigInteger Modulus, BigInteger Exponent, int Size)
    {
        // RSA_PUBLIC_KEY (MS-RDPBCGR 2.2.1.4.3.1.1.1): little-endian, the modulus with eight zero bytes behind it.
        public static PublicKey FromBlob(ReadOnlySpan<byte> blob)
        {
            var reader = new WireReader(blob);
            if (reader.U32() != 0x31415352)
            {
                throw new RdpProtocolException("a licence certificate without an RSA key");
            }

            reader.U32();
            var bits = reader.U32();
            reader.U32();
            var exponent = reader.U32();
            if (bits > 16384)
            {
                throw new RdpProtocolException("an RSA key of impossible size");
            }

            return Checked(new BigInteger(reader.Bytes((int)bits / 8), true), exponent);
        }

        public static PublicKey FromCertificate(ReadOnlySpan<byte> certificate)
        {
            try
            {
                var fields = new AsnReader(certificate.ToArray(), AsnEncodingRules.BER).ReadSequence().ReadSequence();
                var version = new Asn1Tag(TagClass.ContextSpecific, 0, true);
                if (fields.PeekTag().HasSameClassAndValue(version))
                {
                    fields.ReadEncodedValue();
                }

                // The serial number, the signature's algorithm, the issuer, the validity, the subject.
                for (var i = 0; i < 5; i++)
                {
                    fields.ReadEncodedValue();
                }

                var info = fields.ReadSequence();
                info.ReadEncodedValue();
                var key = new AsnReader(info.ReadBitString(out _), AsnEncodingRules.BER).ReadSequence();
                return Checked(key.ReadInteger(), key.ReadInteger());
            }
            catch (AsnContentException exception)
            {
                throw new RdpProtocolException("a licence certificate that cannot be read: " + exception.Message);
            }
        }

        private static PublicKey Checked(BigInteger modulus, BigInteger exponent)
        {
            // Large enough for the 48 bytes to seal, and no larger than anything that makes sense: the server picks
            // these numbers, and the computation must not take forever.
            var size = modulus.Sign > 0 ? modulus.GetByteCount(true) : 0;
            if (size is < 49 or > 2048 || exponent.Sign <= 0 || exponent > uint.MaxValue)
            {
                throw new RdpProtocolException("an RSA key of impossible size");
            }

            return new PublicKey(modulus, exponent, size);
        }

        // RSA the way RDP does it (MS-RDPBCGR 5.3.4.1): the bare operation on little-endian numbers, without any
        // padding, and eight zero bytes behind the result.
        public byte[] Encrypt(ReadOnlySpan<byte> data)
        {
            var result = new byte[Size + 8];
            BigInteger.ModPow(new BigInteger(data, true), Exponent, Modulus).TryWriteBytes(result, out _, true);
            return result;
        }

        public string Hash() => Convert.ToHexString(SHA256.HashData(Modulus.ToByteArray(true, true)));
    }

    // ---- the keys of the exchange (MS-RDPELE 5.1.2 to 5.1.5) -----------------------------------------------

    internal sealed class Keys(byte[] macSalt, byte[] encryption)
    {
        public static Keys Derive(ReadOnlySpan<byte> secret, ReadOnlySpan<byte> clientRandom, ReadOnlySpan<byte> serverRandom)
        {
            var master = Blob(secret, clientRandom, serverRandom);
            var session = Blob(master, serverRandom, clientRandom);
            CryptographicOperations.ZeroMemory(master);
            return new Keys(session[..16], MD5.HashData([.. session.AsSpan(16, 16), .. clientRandom, .. serverRandom]));
        }

        private static byte[] Blob(ReadOnlySpan<byte> secret, ReadOnlySpan<byte> first, ReadOnlySpan<byte> second) =>
        [
            .. Salted(secret, "A"u8, first, second),
            .. Salted(secret, "BB"u8, first, second),
            .. Salted(secret, "CCC"u8, first, second),
        ];

        private static byte[] Salted(ReadOnlySpan<byte> secret, ReadOnlySpan<byte> input, ReadOnlySpan<byte> first, ReadOnlySpan<byte> second) =>
            MD5.HashData([.. secret, .. SHA1.HashData([.. input, .. secret, .. first, .. second])]);

        // Encrypts and decrypts. The cipher starts afresh with every blob.
        public byte[] Crypt(ReadOnlySpan<byte> data)
        {
            using var cipher = new Rc4(encryption);
            return cipher.Process(data);
        }

        public byte[] Mac(ReadOnlySpan<byte> data)
        {
            Span<byte> first = stackalloc byte[40];
            first.Fill(0x36);
            Span<byte> second = stackalloc byte[48];
            second.Fill(0x5C);
            var inner = SHA1.HashData([.. macSalt, .. first, .. BitConverter.GetBytes((uint)data.Length), .. data]);
            return MD5.HashData([.. macSalt, .. second, .. inner]);
        }
    }

    // ---- bytes -----------------------------------------------------------------------------------------------

    private sealed record Product(uint Version, string Company, string Id);

    private static int Length(ref WireReader reader)
    {
        var length = reader.U32();
        return length <= int.MaxValue ? (int)length : throw new RdpProtocolException("a licensing field of impossible length");
    }

    // LICENSE_BINARY_BLOB: a kind, a length, the bytes. The kind is not checked - servers leave garbage in it.
    private static ReadOnlySpan<byte> Blob(ref WireReader reader)
    {
        reader.U16();
        return reader.Bytes(reader.U16());
    }

    private static void Blob(WireWriter writer, int type, ReadOnlySpan<byte> data) => writer.U16(type).U16(data.Length).Bytes(data);

    // The preamble: the kind, version 3.0 with extended errors, the length with these four bytes.
    private static byte[] Message(byte type, WireWriter body) =>
        new WireWriter(body.Length + 4).U8(type).U8(0x83).U16(body.Length + 4).Bytes(body.Span).ToArray();

    private static string Unicode(ReadOnlySpan<byte> bytes) => Encoding.Unicode.GetString(bytes).TrimEnd('\0');

    private static byte[] Ansi(string text) => [.. Encoding.Latin1.GetBytes(text), 0];

    private static string Describe(uint code) => code switch
    {
        0x03 or 0x08 or 0x0C => $"The RDP server did not accept MatGate's part of the licence exchange (code {code}).",
        0x06 => "The RDP server found no licence server for Remote Desktop, and its grace period is over.",
        _ => $"The RDP server refused the connection for licensing reasons (code {code}).",
    };
}
