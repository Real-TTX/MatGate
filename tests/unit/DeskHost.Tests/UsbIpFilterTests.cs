using System.Buffers;
using Mat.Remote.Contracts.Desk;
using Matgate.Agent.Desk;
using Xunit;
using static Matgate.DeskHost.Tests.UsbIpBytes;

namespace Matgate.DeskHost.Tests;

// The host's own look at the USB/IP stream (step 14 B): what the device is decides, the framing is followed byte for byte.
public sealed class UsbIpFilterTests
{
    private const string Bus = "1-2";

    private readonly UsbIpFilter _filter = new();
    private readonly ArrayBufferWriter<byte> _toViewer = new();
    private readonly ArrayBufferWriter<byte> _toHost = new();

    private UsbIpVerdict Host(byte[] bytes, int piece = int.MaxValue) => Feed(bytes, piece, host: true);

    private UsbIpVerdict Viewer(byte[] bytes, int piece = int.MaxValue) => Feed(bytes, piece, host: false);

    private UsbIpVerdict Feed(byte[] bytes, int piece, bool host)
    {
        var verdict = UsbIpVerdict.Go;
        for (var offset = 0; offset < bytes.Length && verdict.IsGo; offset += piece)
        {
            var part = bytes.AsSpan(offset, Math.Min(piece, bytes.Length - offset));
            verdict = host ? _filter.FromHost(part, _toViewer) : _filter.FromViewer(part, _toHost);
        }

        return verdict;
    }

    private void Imported(int deviceClass = 0)
    {
        Assert.True(Host(ImportRequest(Bus)).IsGo);
        Assert.True(Viewer(ImportReply(Bus, deviceClass: deviceClass)).IsGo);
    }

    // The configuration is asked for and answered; the verdict of the answer.
    private UsbIpVerdict Configured(byte[] configuration, uint seqnum = 1, int asked = 255)
    {
        Assert.True(Host(Submit(seqnum, @in: true, 0, asked, GetConfiguration(asked))).IsGo);
        return Viewer(Return(seqnum, configuration.Take(asked).ToArray()));
    }

    [Fact]
    public void A_memory_stick_goes_through_unchanged_with_out_and_in_data()
    {
        var configuration = Configuration(1, MassStorage);
        var hostSide = new List<byte>();
        var viewerSide = new List<byte>();
        void H(byte[] bytes)
        {
            hostSide.AddRange(bytes);
            Assert.True(Host(bytes).IsGo);
        }

        void V(byte[] bytes)
        {
            viewerSide.AddRange(bytes);
            Assert.True(Viewer(bytes).IsGo);
        }

        H(ImportRequest(Bus));
        V(ImportReply(Bus));
        // Windows asks for 9 bytes first (wTotalLength), then for all of it.
        H(Submit(1, @in: true, 0, 9, GetConfiguration(9)));
        V(Return(1, configuration[..9]));
        H(Submit(2, @in: true, 0, configuration.Length, GetConfiguration(configuration.Length)));
        V(Return(2, configuration));
        H(Submit(3, @in: false, 0, 0, SetConfiguration(1)));
        V(Return(3));
        // Bulk OUT with data that looks like a header, bulk IN with data.
        var written = Submit(99, @in: true, 0, 0);
        H(Submit(4, @in: false, 2, written.Length, data: written));
        V(Return(4, actual: written.Length));
        var read = Enumerable.Range(0, 5000).Select(index => (byte)index).ToArray();
        H(Submit(5, @in: true, 1, 8192));
        V(Return(5, read));

        Assert.Equal(hostSide, _toViewer.WrittenSpan.ToArray());
        Assert.Equal(viewerSide, _toHost.WrittenSpan.ToArray());
        Assert.Equal([1], _filter.CheckedConfigurations);
        Assert.Equal((0x0781, 0x5567, Bus), (_filter.Device!.Vid, _filter.Device.Pid, _filter.Device.BusId));
        Assert.False(_filter.SawOtherHid);
    }

    [Fact]
    public void Byte_by_byte_gives_the_same_as_whole_messages()
    {
        var configuration = Configuration(1, MassStorage);
        // Each side in turn, as the two talk (SET_CONFIGURATION only after the configuration was answered), every message fed one byte at a time.
        (byte[] Host, byte[] Viewer)[] turns =
        [
            (ImportRequest(Bus), ImportReply(Bus)),
            (Submit(1, true, 0, configuration.Length, GetConfiguration(configuration.Length)), Return(1, configuration)),
            ([.. Submit(2, false, 0, 0, SetConfiguration(1)), .. Submit(3, false, 2, 700, data: Enumerable.Repeat((byte)0x03, 700).ToArray()), .. Unlink(4, 3)],
                [.. Return(2), .. Return(3, actual: 700), .. UnlinkReturn(4, 0)]),
        ];

        foreach (var (host, viewer) in turns)
        {
            Assert.True(Host(host, piece: 1).IsGo);
            Assert.True(Viewer(viewer, piece: 1).IsGo);
        }

        Assert.Equal(turns.SelectMany(turn => turn.Host), _toViewer.WrittenSpan.ToArray());
        Assert.Equal(turns.SelectMany(turn => turn.Viewer), _toHost.WrittenSpan.ToArray());
    }

    [Fact]
    public void Iso_packet_descriptors_after_an_answer_are_framed_and_the_next_message_is_read_right()
    {
        Imported();
        Assert.True(Configured(Configuration(1, MassStorage)).IsGo);
        Assert.True(Host(Submit(7, @in: true, 1, 64)).IsGo);
        Assert.True(Host(Submit(8, @in: true, 1, 64)).IsGo);
        byte[] answers = [.. Return(7, new byte[10], packets: 2), .. Return(8, new byte[3])];

        Assert.True(Viewer(answers, piece: 7).IsGo);

        Assert.Equal(answers, _toHost.WrittenSpan[^answers.Length..].ToArray());
    }

    [Theory]
    [InlineData("keyboard")]
    [InlineData("mouse")]
    [InlineData("hub")]
    public void A_keyboard_a_mouse_or_a_hub_interface_is_blocked_and_its_descriptor_never_reaches_the_host(string kind)
    {
        Imported();
        var before = _toHost.WrittenCount;
        var face = kind switch { "keyboard" => Keyboard, "mouse" => Mouse, _ => HubInterface };

        var verdict = Configured(Configuration(1, MassStorage, face));

        Assert.Equal((UsbIpVerdictKind.Blocked, DeskUsbReasons.Class), (verdict.Kind, verdict.Reason));
        Assert.Equal(before, _toHost.WrittenCount);
        // Nothing more goes either way.
        Assert.False(Host(Submit(9, true, 0, 8)).IsGo);
        Assert.False(Viewer(UnlinkReturn(9, 0)).IsGo);
    }

    [Fact]
    public void The_boot_keyboard_is_found_in_the_first_short_answer_too()
    {
        Imported();

        var verdict = Configured(Configuration(1, Keyboard), asked: 30);

        Assert.Equal(DeskUsbReasons.Class, verdict.Reason);
    }

    [Fact]
    public void A_hub_as_device_class_is_blocked_at_the_import()
    {
        Assert.True(Host(ImportRequest(Bus)).IsGo);
        var before = _toHost.WrittenCount;

        var verdict = Viewer(ImportReply(Bus, deviceClass: 0x09));

        Assert.Equal((UsbIpVerdictKind.Blocked, DeskUsbReasons.Class), (verdict.Kind, verdict.Reason));
        Assert.Equal(before, _toHost.WrittenCount);
    }

    [Fact]
    public void An_isochronous_endpoint_or_an_audio_interface_is_blocked_as_iso()
    {
        Imported();
        Assert.Equal(DeskUsbReasons.Isochronous, Configured(Configuration(1, IsoVendor)).Reason);

        var other = new UsbIpFilter();
        other.FromHost(ImportRequest(Bus), new ArrayBufferWriter<byte>());
        other.FromViewer(ImportReply(Bus), new ArrayBufferWriter<byte>());
        var configuration = Configuration(1, AudioControl);
        other.FromHost(Submit(1, true, 0, configuration.Length, GetConfiguration(configuration.Length)), new ArrayBufferWriter<byte>());
        Assert.Equal(DeskUsbReasons.Isochronous, other.FromViewer(Return(1, configuration), new ArrayBufferWriter<byte>()).Reason);
    }

    [Fact]
    public void An_isochronous_transfer_is_blocked_whatever_was_checked()
    {
        Imported();
        Assert.True(Configured(Configuration(1, MassStorage)).IsGo);

        var verdict = Host(Submit(5, @in: false, 3, 192, data: new byte[192], packets: 3));

        Assert.Equal(DeskUsbReasons.Isochronous, verdict.Reason);
    }

    [Fact]
    public void A_security_key_goes_and_is_named_as_a_possible_input_device()
    {
        Imported();

        Assert.True(Configured(Configuration(1, SecurityKey)).IsGo);

        Assert.True(_filter.SawOtherHid);
    }

    [Fact]
    public void Set_configuration_before_the_complete_descriptor_was_checked_is_blocked()
    {
        Imported();

        Assert.Equal(DeskUsbReasons.BadOffer, Host(Submit(1, false, 0, 0, SetConfiguration(1))).Reason);
    }

    [Fact]
    public void Set_configuration_after_only_the_first_nine_bytes_is_blocked_and_of_another_value_too()
    {
        Imported();
        var configuration = Configuration(1, MassStorage);
        Assert.True(Configured(configuration, asked: 9).IsGo);
        Assert.Equal(DeskUsbReasons.BadOffer, Host(Submit(2, false, 0, 0, SetConfiguration(1))).Reason);

        var other = new UsbIpFilter();
        other.FromHost(ImportRequest(Bus), new ArrayBufferWriter<byte>());
        other.FromViewer(ImportReply(Bus), new ArrayBufferWriter<byte>());
        other.FromHost(Submit(1, true, 0, configuration.Length, GetConfiguration(configuration.Length)), new ArrayBufferWriter<byte>());
        Assert.True(other.FromViewer(Return(1, configuration), new ArrayBufferWriter<byte>()).IsGo);
        Assert.Equal(DeskUsbReasons.BadOffer, other.FromHost(Submit(2, false, 0, 0, SetConfiguration(2)), new ArrayBufferWriter<byte>()).Reason);
        // Unconfiguring (0) is always allowed.
        var third = new UsbIpFilter();
        third.FromHost(ImportRequest(Bus), new ArrayBufferWriter<byte>());
        third.FromViewer(ImportReply(Bus), new ArrayBufferWriter<byte>());
        Assert.True(third.FromHost(Submit(1, false, 0, 0, SetConfiguration(0)), new ArrayBufferWriter<byte>()).IsGo);
    }

    [Fact]
    public void An_unlinked_transfer_gets_no_answer_after_its_unlink_was_confirmed()
    {
        Imported();
        Assert.True(Host(Submit(5, true, 1, 512)).IsGo);
        Assert.True(Host(Unlink(6, 5)).IsGo);
        Assert.True(Viewer(UnlinkReturn(6, -104)).IsGo);

        Assert.Equal(UsbIpVerdictKind.Broken, Viewer(Return(5, new byte[4])).Kind);
    }

    public static TheoryData<string> Broken => ["first", "early", "command", "unknown", "too-long", "refused", "other-bus", "reply-first", "bad-descriptor"];

    [Theory]
    [MemberData(nameof(Broken))]
    public void A_stream_that_is_not_usbip_as_it_must_be_is_broken(string how)
    {
        var verdict = how switch
        {
            "first" => Host(Submit(1, true, 0, 8)),
            "early" => Host([.. ImportRequest(Bus), .. Submit(1, true, 0, 8)]),
            "reply-first" => Viewer(ImportReply(Bus)),
            _ => Next(),
        };

        Assert.NotEqual(UsbIpVerdictKind.Go, verdict.Kind);

        UsbIpVerdict Next()
        {
            Assert.True(Host(ImportRequest(Bus)).IsGo);
            switch (how)
            {
                case "refused":
                    return Viewer(ImportReply(Bus, status: 1));
                case "other-bus":
                    return Viewer(ImportReply("9-9"));
            }

            Assert.True(Viewer(ImportReply(Bus)).IsGo);
            return how switch
            {
                "command" => Host(Header(7, 1, 0, 0)),
                "unknown" => Viewer(Return(42, new byte[4])),
                "too-long" => SubmitThen(Return(1, new byte[16])),
                _ => Configured([9, 0x04, 0, 0, 0, 0, 0, 0, 0]),
            };
        }

        UsbIpVerdict SubmitThen(byte[] answer)
        {
            Assert.True(Host(Submit(1, true, 1, 8)).IsGo);
            return Viewer(answer);
        }
    }

    [Fact]
    public void The_configuration_check_reads_descriptors_exactly()
    {
        var complete = UsbIpFilter.CheckConfiguration(Configuration(3, MassStorage));
        Assert.Equal((null, true, 3), (complete.Blocked, complete.Complete, complete.Value));

        var partial = UsbIpFilter.CheckConfiguration(Configuration(3, MassStorage)[..20]);
        Assert.Equal((null, false), (partial.Blocked, partial.Complete));

        // A descriptor of length 0 would loop for ever: it is not one.
        byte[] zero = [.. Configuration(1, MassStorage)[..9], 0, 0x04];
        zero[2] = (byte)zero.Length;
        Assert.Equal(DeskUsbReasons.BadOffer, UsbIpFilter.CheckConfiguration(zero).Blocked);

        // A complete descriptor whose last part runs over its length.
        var over = Configuration(1, MassStorage);
        over[^7] = 9;
        Assert.Equal(DeskUsbReasons.BadOffer, UsbIpFilter.CheckConfiguration(over).Blocked);
    }
}
