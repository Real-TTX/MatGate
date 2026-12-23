using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace Matgate.Display.Rdp.Tests;

// The licence exchange of terminal servers (MS-RDPELE). The layout of the messages is checked against the recorded ones
// in chapter 4 of the specification. Those do not carry the keys they are sealed with (see SpecificationExamples), so
// the cryptography is checked by itself: RSA against a signature of Microsoft's, the keys and checksums against values
// from a second implementation.
public sealed class LicensingTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "matgate-rdp-licences-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, true);
        }
    }

    private static readonly byte[] ServerRandom = SpecificationExamples.LicenseRequest[4..36];
    private static readonly byte[] ClientRandom = SpecificationExamples.NewLicenseRequest[12..44];

    // Where the certificate chain starts in the request.
    private static readonly int CertificateAt = SpecificationExamples.LicenseRequest.AsSpan().IndexOf<byte>([0x02, 0x00, 0x00, 0x80, 0x02, 0x00, 0x00, 0x00, 0xF5, 0x02]);

    private static RdpLicensing.Keys ExampleKeys() => RdpLicensing.Keys.Derive(SpecificationExamples.Secret, ClientRandom, ServerRandom);

    private static RdpLicensing Example(RdpLicenseStore store) =>
        new(store, "Administrator", "RODENT") { FixedRandom = ClientRandom, FixedSecret = SpecificationExamples.Secret };

    // The messages of the server in the layout of 4.4 and 4.6, sealed with the keys of this exchange.
    private static byte[] Challenge()
    {
        var content = Encoding.Unicode.GetBytes("TEST\0");
        return [.. SpecificationExamples.PlatformChallenge[..12], .. ExampleKeys().Crypt(content), .. ExampleKeys().Mac(content)];
    }

    private static byte[] NewLicense()
    {
        var content = SpecificationExamples.NewLicenseContent;
        // 4.6 begins like this: 0x807 bytes in all, a blob of 0x7EF bytes.
        return [0x03, 0x03, 0x07, 0x08, 0x09, 0x00, 0xEF, 0x07, .. ExampleKeys().Crypt(content), .. ExampleKeys().Mac(content)];
    }

    [Fact]
    public void Without_a_licence_the_answer_is_the_recorded_request_for_a_new_one()
    {
        var licensing = Example(new RdpLicenseStore());
        var answer = licensing.Receive(SpecificationExamples.LicenseRequest);

        // Everything but the 256 sealed bytes: those in the specification hold another secret than the one printed there.
        var recorded = SpecificationExamples.NewLicenseRequest;
        Assert.Equal(recorded.Length, answer!.Length);
        Assert.Equal(Convert.ToHexString(recorded[..0x30]), Convert.ToHexString(answer[..0x30]));
        Assert.Equal(Convert.ToHexString(recorded[0x130..]), Convert.ToHexString(answer[0x130..]));
        var (key, _) = RdpLicensing.ReadCertificate(SpecificationExamples.LicenseRequest.AsSpan(CertificateAt));
        Assert.Equal((256, new BigInteger(65537)), (key.Size, key.Exponent));
        Assert.Equal(key.Encrypt(SpecificationExamples.Secret), answer[0x30..0x138]);
        Assert.False(licensing.HasPresented);
        Assert.False(licensing.IsComplete);
    }

    [Fact]
    public void The_keys_seal_and_sign_as_a_second_implementation_does()
    {
        // From a separate implementation of 5.1.2 to 5.1.5, itself checked against the known answers in the tests of
        // another RDP client.
        var content = Encoding.Unicode.GetBytes("TEST\0");
        Assert.Equal("BF9720B954B30C27DC7B", Convert.ToHexString(ExampleKeys().Crypt(content)));
        Assert.Equal("E452A73830B396466BDA2A6DCADA4558", Convert.ToHexString(ExampleKeys().Mac(content)));
    }

    [Fact]
    public void The_answer_to_a_challenge_is_laid_out_like_the_recorded_one()
    {
        var store = new RdpLicenseStore(_folder);
        var licensing = Example(store);
        licensing.Receive(SpecificationExamples.LicenseRequest);
        var answer = licensing.Receive(Challenge())!;

        var recorded = SpecificationExamples.PlatformChallengeResponse;
        Assert.Equal(recorded.Length, answer.Length);
        Assert.Equal(recorded[..4], answer[..4]);
        // The kind of the blobs is 9 in the text of the specification and 1 in the recording; servers ignore it.
        Assert.Equal((9, 9), (answer[4], answer[26]));
        Assert.Equal(recorded[6..8], answer[6..8]);
        Assert.Equal(recorded[28..30], answer[28..30]);

        // What 4.5 shows decrypted: version 1.0, Win32, detail level 3, the challenge.
        var keys = ExampleKeys();
        var response = keys.Crypt(answer.AsSpan(8, 18));
        Assert.Equal("000100010300" + "0A00" + "54004500530054000000", Convert.ToHexString(response));
        var device = keys.Crypt(answer.AsSpan(30, 20));
        Assert.Equal(RdpLicensing.PlatformId, BinaryPrimitives.ReadUInt32LittleEndian(device));
        Assert.Equal(store.DeviceId(), device[4..]);
        Assert.Equal(answer[50..], keys.Mac([.. response, .. device]));
    }

    [Fact]
    public void The_recorded_licence_is_stored_and_shown_at_the_next_connection()
    {
        var first = Example(new RdpLicenseStore(_folder));
        first.Receive(SpecificationExamples.LicenseRequest);
        first.Receive(Challenge());
        Assert.Null(first.Receive(NewLicense()));
        Assert.True(first.IsComplete);

        // The next start of the program.
        var store = new RdpLicenseStore(_folder);
        var second = Example(store);
        var answer = second.Receive(SpecificationExamples.LicenseRequest)!;
        Assert.True(second.HasPresented);
        Assert.Equal(0x12, answer[0]);
        Assert.Equal(answer.Length, BinaryPrimitives.ReadUInt16LittleEndian(answer.AsSpan(2)));

        // Laid out like the recorded message (4.3): the licence of 0x799 bytes as it came, behind the sealed secret.
        Assert.Equal(SpecificationExamples.LicenseInfo[4..12], answer[4..12]);
        Assert.Equal(SpecificationExamples.LicenseInfo[0x138..0x13C], answer[0x138..0x13C]);
        Assert.Equal(SpecificationExamples.NewLicenseContent[^0x799..], answer[0x13C..0x8D5]);

        Assert.Equal(SpecificationExamples.LicenseInfo.Length, answer.Length);
        var device = ExampleKeys().Crypt(answer.AsSpan(0x8D9, 20));
        Assert.Equal(store.DeviceId(), device[4..]);
        Assert.Equal(answer[0x8ED..], ExampleKeys().Mac(device));
    }

    [Fact]
    public void A_licence_the_server_refuses_is_forgotten()
    {
        var first = Example(new RdpLicenseStore(_folder));
        first.Receive(SpecificationExamples.LicenseRequest);
        first.Receive(NewLicense());

        var second = Example(new RdpLicenseStore(_folder));
        second.Receive(SpecificationExamples.LicenseRequest);
        // ERR_INVALID_CLIENT, ST_TOTAL_ABORT, an empty blob.
        Assert.Throws<RdpException>(() => second.Receive([0xFF, 0x03, 0x10, 0x00, 0x08, 0, 0, 0, 0x01, 0, 0, 0, 0x04, 0, 0, 0]));
        second.ForgetPresented();

        var third = Example(new RdpLicenseStore(_folder));
        Assert.Equal(0x13, third.Receive(SpecificationExamples.LicenseRequest)![0]);
    }

    [Fact]
    public void An_older_licence_is_not_enough_for_a_newer_server()
    {
        var store = new RdpLicenseStore(_folder);
        store.Save("issuer", "Microsoft Corporation", "A02", 0x000A0000, [1, 2, 3]);
        Assert.Equal([1, 2, 3], store.Find("issuer", "Microsoft Corporation", "A02", 0x000A0000));
        Assert.Equal([1, 2, 3], store.Find("issuer", "Microsoft Corporation", "A02", 0x00060002));
        Assert.Null(store.Find("issuer", "Microsoft Corporation", "A02", 0x000B0000));
        // Never to the servers of somebody else.
        Assert.Null(store.Find("other", "Microsoft Corporation", "A02", 0x000A0000));
    }

    [Fact]
    public void The_device_id_outlasts_the_program_and_differs_between_folders()
    {
        var id = new RdpLicenseStore(_folder).DeviceId();
        Assert.Equal(16, id.Length);
        Assert.Equal(id, new RdpLicenseStore(_folder).DeviceId());
        Assert.NotEqual(id, new RdpLicenseStore(Path.Combine(_folder, "other")).DeviceId());
        Assert.Equal(new RdpLicenseStore().DeviceId(), new RdpLicenseStore().DeviceId());
    }

    // The message every Windows sends that is no terminal server, and terminal servers with licences per user or in
    // their grace period after the request (MS-RDPBCGR 2.2.1.12: STATUS_VALID_CLIENT, ST_NO_TRANSITION, an empty blob).
    private static readonly byte[] ValidClient = [0xFF, 0x03, 0x10, 0x00, 0x07, 0, 0, 0, 0x02, 0, 0, 0, 0x04, 0, 0, 0];

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void The_exchange_ends_wherever_the_server_is_content(bool asked, bool challenged)
    {
        var licensing = Example(new RdpLicenseStore(_folder));
        if (asked)
        {
            licensing.Receive(SpecificationExamples.LicenseRequest);
        }

        if (challenged)
        {
            licensing.Receive(Challenge());
        }

        Assert.Null(licensing.Receive(ValidClient));
        Assert.True(licensing.IsComplete);
    }

    [Fact]
    public void A_changed_message_is_refused()
    {
        var licensing = Example(new RdpLicenseStore(_folder));
        licensing.Receive(SpecificationExamples.LicenseRequest);
        var challenge = Challenge();
        challenge[12] ^= 1;
        Assert.Throws<RdpProtocolException>(() => licensing.Receive(challenge));
        var license = NewLicense();
        license[^1] ^= 1;
        Assert.Throws<RdpProtocolException>(() => licensing.Receive(license));
        Assert.False(licensing.IsComplete);
    }

    [Fact]
    public void Messages_out_of_order_or_cut_short_end_in_a_clean_error()
    {
        Assert.Throws<RdpProtocolException>(() => Example(new RdpLicenseStore()).Receive(SpecificationExamples.PlatformChallenge));
        Assert.Throws<RdpProtocolException>(() => Example(new RdpLicenseStore()).Receive(NewLicense()));
        var request = SpecificationExamples.LicenseRequest;
        // Up to the end of the certificate; the list of issuers behind it is not read.
        for (var length = 0; length < 0x882; length += 7)
        {
            Assert.Throws<RdpProtocolException>(() => Example(new RdpLicenseStore()).Receive(request.AsSpan(0, length)));
        }
    }

    [Fact]
    public void Microsofts_own_certificate_format_gives_its_key()
    {
        // The certificate of MS-RDPBCGR 4.1.4: 512 bits, little-endian, exponent 65537.
        var (key, issuer) = RdpLicensing.ReadCertificate(SpecificationExamples.ConnectResponse.AsSpan(0x99, 184));
        Assert.Equal(64, key.Size);
        Assert.Equal(65537, key.Exponent);
        Assert.Equal([0xCB, 0x81, 0xFE, 0xBA], key.Modulus.ToByteArray(true)[..4]);
        Assert.Equal(key.Hash(), issuer);


        // Microsoft's signature at its end, opened with the public key everybody has (5.3.3.1.1): the same bare
        // operation as for the secret, and there is only one right result - the hash of the fields before it.
        var certificate = SpecificationExamples.ConnectResponse[0x99..];
        var signing = new RdpLicensing.PublicKey(
            new BigInteger(Convert.FromHexString("3D3A5EBD72433EC94DBBC11E4ABA5FCB3E882087EFF5C1E2D7B76B9AF2524595CE63656B583AFEEF7CE7BFFE3DF65C7D6C5E06091AF561BB2093095F056DEA87"), true),
            0xC0887B5B,
            64);
        var opened = signing.Encrypt(certificate.AsSpan(112, 64));
        Assert.Equal(MD5.HashData(certificate.AsSpan(0, 108)), opened[..16]);
        Assert.Equal([0x00, .. Enumerable.Repeat((byte)0xFF, 45), 0x01, 0x00], opened[16..64]);
        // The buffer is eight zero bytes longer than the key (5.3.4.1).
        Assert.Equal(new byte[8], opened[64..]);
    }

    [Fact]
    public void Licences_go_by_the_key_of_the_licence_server_not_of_the_terminal_server()
    {
        // The chain in 4.1: the licence server's certificate, then the terminal server's.
        var chain = SpecificationExamples.LicenseRequest.AsSpan(CertificateAt);
        var first = RdpLicensing.PublicKey.FromCertificate(chain.Slice(12, 0x2F5));
        var (key, issuer) = RdpLicensing.ReadCertificate(chain);
        Assert.Equal(first.Hash(), issuer);
        Assert.NotEqual(key.Hash(), issuer);
    }

    [Fact]
    public void A_licensing_message_is_told_from_one_of_the_session()
    {
        // SEC_LICENSE_PKT and the preamble.
        Assert.True(RdpClient.IsLicensing([0x80, 0x00, 0x00, 0x00, .. ValidClient]));
        Assert.True(RdpClient.IsLicensing([0x80, 0x02, 0x00, 0x00, .. SpecificationExamples.LicenseRequest]));

        // A redirection of 0x28D bytes, its length with the same bit set.
        var redirection = new byte[0x28D];
        new byte[] { 0x8D, 0x02, 0x0A, 0x00, 0xEA, 0x03 }.CopyTo(redirection, 0);
        Assert.False(RdpClient.IsLicensing(redirection));
    }
}
