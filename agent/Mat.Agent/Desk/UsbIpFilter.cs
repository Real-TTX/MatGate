using System.Buffers;
using System.Buffers.Binary;
using System.Text;
using Mat.Remote.Contracts.Desk;

namespace Matgate.Agent.Desk;

public enum UsbIpVerdictKind
{
    // Go on: what was written to `forward` may go.
    Go,

    // The device is one the host does not take (Reason: DeskUsbReasons.Class / Isochronous / BadOffer). The bytes that showed it were not forwarded.
    Blocked,

    // The stream is not USB/IP as it must be (Reason: a sentence for the log). Nothing more may go.
    Broken,
}

public readonly record struct UsbIpVerdict(UsbIpVerdictKind Kind, string? Reason = null)
{
    public static UsbIpVerdict Go => new(UsbIpVerdictKind.Go);

    public static UsbIpVerdict Block(string reason) => new(UsbIpVerdictKind.Blocked, reason);

    public static UsbIpVerdict Broke(string why) => new(UsbIpVerdictKind.Broken, why);

    public bool IsGo => Kind == UsbIpVerdictKind.Go;
}

// What the viewer's USB/IP server said about the device in OP_REP_IMPORT.
public sealed record UsbIpDevice(string BusId, int Vid, int Pid, int DeviceClass, int DeviceSubClass, int DeviceProtocol, int Speed, int Configurations);

// The host's own look at a USB/IP connection between its virtual host controller (the "host" side: OP_REQ_IMPORT, CMD_SUBMIT, CMD_UNLINK) and the viewer's USB/IP server (the "viewer" side:
// OP_REP_IMPORT, RET_SUBMIT, RET_UNLINK) - https://docs.kernel.org/usb/usbip_protocol.html. Step 14 B: what the device really is decides, not what the viewer said in its offer, so the filter reads
// the descriptors the device gives and lets nothing through that would make it something the host does not take:
//  - a hub as device class (OP_REP_IMPORT bDeviceClass 9);
//  - in any configuration descriptor (the answer to GET_DESCRIPTOR(CONFIGURATION) on endpoint 0): a HID boot keyboard or mouse, a hub interface (both DeskUsbReasons.Class), an isochronous
//    endpoint or an audio/video interface (DeskUsbReasons.Isochronous) - that answer is held back whole and never reaches the host's controller;
//  - SET_CONFIGURATION of a configuration whose complete descriptor was not checked (DeskUsbReasons.BadOffer), and any isochronous transfer at all (DeskUsbReasons.Isochronous).
// Everything else passes unchanged and in order. The framing is followed exactly (48-byte headers, big-endian; OUT data after CMD_SUBMIT, IN data after RET_SUBMIT, iso packet descriptors
// when number_of_packets > 0); anything that does not fit is Broken. Once a verdict is not Go, every later call returns it again. The two sides may be fed from two threads.
public sealed class UsbIpFilter
{
    public const int OpReqImport = 0x8003;
    public const int OpRepImport = 0x0003;
    public const int CmdSubmit = 1;
    public const int CmdUnlink = 2;
    public const int RetSubmit = 3;
    public const int RetUnlink = 4;
    public const int HeaderBytes = 48;
    public const int ImportRequestBytes = 40;
    public const int ImportReplyBytes = 320;
    public const int IsoDescriptorBytes = 16;
    public const int MaxIsoPackets = 1024;

    // The most one transfer may carry. Bulk transfers of real devices stay far below; more is taken as a broken stream.
    public const int MaxTransfer = 16 * 1024 * 1024;

    // Transfers that may be in flight at once (submitted, not yet answered).
    public const int MaxPending = 16 * 1024;

    private const int EConnReset = -104;

    private readonly object _gate = new();
    private readonly Dictionary<uint, Submitted> _pending = [];
    private readonly Dictionary<uint, uint> _unlinks = [];
    private readonly HashSet<int> _checked = [];
    private readonly Side _host = new();
    private readonly Side _viewer = new();
    private UsbIpVerdict _verdict = UsbIpVerdict.Go;
    private Phase _phase = Phase.Request;

    private enum Phase
    {
        // The host's controller asks for the device (OP_REQ_IMPORT).
        Request,

        // Waiting for the viewer's OP_REP_IMPORT.
        Reply,

        // The device is imported: transfers.
        Transfers,
    }

    private enum Kind
    {
        Other,
        Configuration,
    }

    private readonly record struct Submitted(bool In, int Length, Kind Kind);

    private sealed class Side
    {
        // Bytes that came but are not decided yet: a part of a header, or a held answer that is not complete.
        public byte[] Rest = [];

        // Bytes of the message at hand that pass through as they come (transfer data).
        public long Pass;
    }

    // The bus id the host's controller asked for (OP_REQ_IMPORT), and the device the viewer's server answered with.
    public string? RequestedBusId { get; private set; }

    public UsbIpDevice? Device { get; private set; }

    // A HID interface that is no boot keyboard or mouse (a security key, a dongle) was seen in a configuration that was let through.
    public bool SawOtherHid { get; private set; }

    // The configurations (bConfigurationValue) whose complete descriptor was checked and let through.
    public IReadOnlyCollection<int> CheckedConfigurations
    {
        get
        {
            lock (_gate)
            {
                return [.. _checked];
            }
        }
    }

    public UsbIpVerdict Verdict
    {
        get
        {
            lock (_gate)
            {
                return _verdict;
            }
        }
    }

    // Bytes from the host's virtual controller (towards the viewer). What may go is appended to `forward`.
    public UsbIpVerdict FromHost(ReadOnlySpan<byte> data, IBufferWriter<byte> forward) => Feed(_host, data, forward, host: true);

    // Bytes from the viewer's USB/IP server (towards the host's controller).
    public UsbIpVerdict FromViewer(ReadOnlySpan<byte> data, IBufferWriter<byte> forward) => Feed(_viewer, data, forward, host: false);

    private UsbIpVerdict Feed(Side side, ReadOnlySpan<byte> data, IBufferWriter<byte> forward, bool host)
    {
        lock (_gate)
        {
            if (!_verdict.IsGo)
            {
                return _verdict;
            }

            byte[]? joined = null;
            var input = data;
            if (side.Rest.Length > 0)
            {
                joined = new byte[side.Rest.Length + data.Length];
                side.Rest.CopyTo(joined, 0);
                data.CopyTo(joined.AsSpan(side.Rest.Length));
                input = joined;
            }

            var position = 0;
            while (true)
            {
                if (side.Pass > 0)
                {
                    var take = (int)Math.Min(side.Pass, input.Length - position);
                    forward.Write(input.Slice(position, take));
                    position += take;
                    side.Pass -= take;
                    if (side.Pass > 0)
                    {
                        break;
                    }

                    continue;
                }

                if (position == input.Length)
                {
                    break;
                }

                var verdict = host ? HostStep(input[position..], forward, side, out var used) : ViewerStep(input[position..], forward, side, out used);
                if (!verdict.IsGo)
                {
                    _verdict = verdict;
                    side.Rest = [];
                    return verdict;
                }

                if (used == 0)
                {
                    break;
                }

                position += used;
            }

            side.Rest = input[position..].ToArray();
            return UsbIpVerdict.Go;
        }
    }

    // ---- the host's controller: OP_REQ_IMPORT, then CMD_SUBMIT / CMD_UNLINK

    private UsbIpVerdict HostStep(ReadOnlySpan<byte> input, IBufferWriter<byte> forward, Side side, out int used)
    {
        used = 0;
        switch (_phase)
        {
            case Phase.Request:
                if (input.Length < 8)
                {
                    return UsbIpVerdict.Go;
                }

                if (BinaryPrimitives.ReadUInt16BigEndian(input[2..]) != OpReqImport)
                {
                    return UsbIpVerdict.Broke($"The host's controller began with operation 0x{BinaryPrimitives.ReadUInt16BigEndian(input[2..]):x4}, not OP_REQ_IMPORT.");
                }

                if (input.Length < ImportRequestBytes)
                {
                    return UsbIpVerdict.Go;
                }

                RequestedBusId = Text(input.Slice(8, 32));
                forward.Write(input[..ImportRequestBytes]);
                used = ImportRequestBytes;
                _phase = Phase.Reply;
                return UsbIpVerdict.Go;

            case Phase.Reply:
                return UsbIpVerdict.Broke("The host's controller sent before the import was answered.");
        }

        if (input.Length < HeaderBytes)
        {
            return UsbIpVerdict.Go;
        }

        var command = BinaryPrimitives.ReadUInt32BigEndian(input);
        var seqnum = BinaryPrimitives.ReadUInt32BigEndian(input[4..]);
        var direction = BinaryPrimitives.ReadUInt32BigEndian(input[12..]);
        var endpoint = BinaryPrimitives.ReadUInt32BigEndian(input[16..]);
        switch (command)
        {
            case CmdSubmit:
                var length = BinaryPrimitives.ReadInt32BigEndian(input[24..]);
                var packets = Packets(BinaryPrimitives.ReadInt32BigEndian(input[32..]));
                var setup = input.Slice(40, 8);
                if (direction > 1 || length is < 0 or > MaxTransfer || packets < 0 || endpoint > 15)
                {
                    return UsbIpVerdict.Broke("A CMD_SUBMIT of the host's controller is not one.");
                }

                if (packets > 0)
                {
                    // An isochronous transfer: only to an isochronous endpoint, which no device that was let through has.
                    return UsbIpVerdict.Block(DeskUsbReasons.Isochronous);
                }

                var kind = Kind.Other;
                if (endpoint == 0)
                {
                    if (setup[0] == 0x00 && setup[1] == 0x09 && setup[2] != 0 && !_checked.Contains(setup[2]))
                    {
                        // SET_CONFIGURATION of a configuration nobody checked.
                        return UsbIpVerdict.Block(DeskUsbReasons.BadOffer);
                    }

                    if (direction == 1 && setup[0] == 0x80 && setup[1] == 0x06 && setup[3] == 0x02)
                    {
                        kind = Kind.Configuration;
                    }
                }

                if (_pending.Count >= MaxPending || _pending.ContainsKey(seqnum))
                {
                    return UsbIpVerdict.Broke("The host's controller has too many transfers open, or one seqnum twice.");
                }

                _pending[seqnum] = new Submitted(direction == 1, length, kind);
                forward.Write(input[..HeaderBytes]);
                used = HeaderBytes;
                side.Pass = direction == 0 ? length : 0;
                return UsbIpVerdict.Go;

            case CmdUnlink:
                if (_unlinks.Count >= MaxPending)
                {
                    return UsbIpVerdict.Broke("The host's controller has too many unlinks open.");
                }

                _unlinks[seqnum] = BinaryPrimitives.ReadUInt32BigEndian(input[20..]);
                forward.Write(input[..HeaderBytes]);
                used = HeaderBytes;
                return UsbIpVerdict.Go;

            default:
                return UsbIpVerdict.Broke($"The host's controller sent command {command}.");
        }
    }

    // ---- the viewer's server: OP_REP_IMPORT, then RET_SUBMIT / RET_UNLINK

    private UsbIpVerdict ViewerStep(ReadOnlySpan<byte> input, IBufferWriter<byte> forward, Side side, out int used)
    {
        used = 0;
        switch (_phase)
        {
            case Phase.Request:
                return UsbIpVerdict.Broke("The viewer sent before the host's controller asked for the device.");

            case Phase.Reply:
                if (input.Length < 8)
                {
                    return UsbIpVerdict.Go;
                }

                if (BinaryPrimitives.ReadUInt16BigEndian(input[2..]) != OpRepImport)
                {
                    return UsbIpVerdict.Broke("The viewer did not answer with OP_REP_IMPORT.");
                }

                if (BinaryPrimitives.ReadUInt32BigEndian(input[4..]) is var status and not 0)
                {
                    return UsbIpVerdict.Broke($"The viewer's USB/IP server refused the import (status {status}).");
                }

                if (input.Length < ImportReplyBytes)
                {
                    return UsbIpVerdict.Go;
                }

                var device = new UsbIpDevice(
                    Text(input.Slice(8 + 256, 32)),
                    BinaryPrimitives.ReadUInt16BigEndian(input[308..]),
                    BinaryPrimitives.ReadUInt16BigEndian(input[310..]),
                    input[314],
                    input[315],
                    input[316],
                    (int)BinaryPrimitives.ReadUInt32BigEndian(input[304..]),
                    input[318]);
                if (RequestedBusId is { } asked && asked != device.BusId)
                {
                    return UsbIpVerdict.Broke("The viewer answered with another device than the one asked for.");
                }

                Device = device;
                if (device.DeviceClass == DeskUsbClasses.Hub)
                {
                    return UsbIpVerdict.Block(DeskUsbReasons.Class);
                }

                if (device.DeviceClass is DeskUsbClasses.Audio or DeskUsbClasses.Video or DeskUsbClasses.AudioVideo)
                {
                    return UsbIpVerdict.Block(DeskUsbReasons.Isochronous);
                }

                forward.Write(input[..ImportReplyBytes]);
                used = ImportReplyBytes;
                _phase = Phase.Transfers;
                return UsbIpVerdict.Go;
        }

        if (input.Length < HeaderBytes)
        {
            return UsbIpVerdict.Go;
        }

        var command = BinaryPrimitives.ReadUInt32BigEndian(input);
        var seqnum = BinaryPrimitives.ReadUInt32BigEndian(input[4..]);
        switch (command)
        {
            case RetSubmit:
                if (!_pending.TryGetValue(seqnum, out var submitted))
                {
                    return UsbIpVerdict.Broke($"The viewer answered transfer {seqnum}, which was not asked for.");
                }

                var status = BinaryPrimitives.ReadInt32BigEndian(input[20..]);
                var actual = BinaryPrimitives.ReadInt32BigEndian(input[24..]);
                var packets = Packets(BinaryPrimitives.ReadInt32BigEndian(input[32..]));
                if (actual < 0 || actual > submitted.Length || packets < 0)
                {
                    return UsbIpVerdict.Broke("A RET_SUBMIT of the viewer is not one.");
                }

                var payload = (long)(submitted.In ? actual : 0) + (long)packets * IsoDescriptorBytes;
                if (submitted.Kind == Kind.Configuration && submitted.In)
                {
                    // The configuration descriptor: held back whole until it is checked.
                    if (input.Length < HeaderBytes + payload)
                    {
                        return UsbIpVerdict.Go;
                    }

                    if (status == 0)
                    {
                        var check = CheckConfiguration(input.Slice(HeaderBytes, actual));
                        if (check.Blocked is { } reason)
                        {
                            return UsbIpVerdict.Block(reason);
                        }

                        SawOtherHid |= check.OtherHid;
                        if (check.Complete)
                        {
                            _checked.Add(check.Value);
                        }
                    }

                    _pending.Remove(seqnum);
                    forward.Write(input[..(int)(HeaderBytes + payload)]);
                    used = (int)(HeaderBytes + payload);
                    return UsbIpVerdict.Go;
                }

                _pending.Remove(seqnum);
                forward.Write(input[..HeaderBytes]);
                used = HeaderBytes;
                side.Pass = payload;
                return UsbIpVerdict.Go;

            case RetUnlink:
                if (_unlinks.Remove(seqnum, out var unlinked) && BinaryPrimitives.ReadInt32BigEndian(input[20..]) == EConnReset)
                {
                    // The transfer was taken back before it was done: no RET_SUBMIT comes for it.
                    _pending.Remove(unlinked);
                }

                forward.Write(input[..HeaderBytes]);
                used = HeaderBytes;
                return UsbIpVerdict.Go;

            default:
                return UsbIpVerdict.Broke($"The viewer sent command {command}.");
        }
    }

    // number_of_packets: -1 (0xffffffff) or 0 for a transfer that is not isochronous; 1..1024 iso packets; anything else -1 (broken).
    private static int Packets(int value) => value is -1 or 0 ? 0 : value is > 0 and <= MaxIsoPackets ? value : -1;

    private static string Text(ReadOnlySpan<byte> field)
    {
        var end = field.IndexOf((byte)0);
        return Encoding.ASCII.GetString(end < 0 ? field : field[..end]);
    }

    public readonly record struct ConfigurationCheck(string? Blocked, bool Complete, int Value, bool OtherHid);

    // One answer to GET_DESCRIPTOR(CONFIGURATION): the configuration descriptor and what follows it (wTotalLength bytes when complete, fewer when the host asked for fewer). Blocked: a HID boot
    // keyboard/mouse or a hub interface (Class), an isochronous endpoint or an audio/video interface (Isochronous), a descriptor that is not one (BadOffer). Complete: all wTotalLength bytes were seen.
    public static ConfigurationCheck CheckConfiguration(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4)
        {
            // Too short to say anything (no interface in it): it may go, it counts for nothing.
            return new ConfigurationCheck(data.Length >= 2 && data[1] != 0x02 ? DeskUsbReasons.BadOffer : null, false, 0, false);
        }

        var total = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
        if (data[1] != 0x02 || data[0] < 9 || total < 9)
        {
            return new ConfigurationCheck(DeskUsbReasons.BadOffer, false, 0, false);
        }

        var complete = data.Length >= total;
        var limit = Math.Min(data.Length, (int)total);
        var otherHid = false;
        var iso = false;
        var media = false;
        for (var offset = 0; offset + 2 <= limit;)
        {
            int length = data[offset];
            var type = data[offset + 1];
            if (length < 2)
            {
                return new ConfigurationCheck(DeskUsbReasons.BadOffer, false, 0, false);
            }

            if (offset + length > limit)
            {
                if (complete)
                {
                    return new ConfigurationCheck(DeskUsbReasons.BadOffer, false, 0, false);
                }

                break;
            }

            if (type == 0x04 && length >= 9)
            {
                int cls = data[offset + 5], subClass = data[offset + 6], protocol = data[offset + 7];
                if (DeskUsbClasses.IsBootKeyboardOrMouse(cls, subClass, protocol) || cls == DeskUsbClasses.Hub)
                {
                    return new ConfigurationCheck(DeskUsbReasons.Class, false, 0, false);
                }

                media |= cls is DeskUsbClasses.Audio or DeskUsbClasses.Video or DeskUsbClasses.AudioVideo;
                otherHid |= cls == DeskUsbClasses.Hid;
            }
            else if (type == 0x05 && length >= 7 && (data[offset + 3] & 0x03) == 0x01)
            {
                iso = true;
            }

            offset += length;
        }

        if (iso || media)
        {
            return new ConfigurationCheck(DeskUsbReasons.Isochronous, false, 0, false);
        }

        return new ConfigurationCheck(null, complete, data.Length >= 6 ? data[5] : 0, otherHid);
    }
}
