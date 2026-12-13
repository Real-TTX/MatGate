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
//  - a hub as device class (OP_REP_IMPORT bDeviceClass 9, and the same in the device descriptor the device gives itself: GET_DESCRIPTOR(DEVICE));
//  - in any configuration descriptor (the answer to GET_DESCRIPTOR(CONFIGURATION) or GET_DESCRIPTOR(OTHER_SPEED_CONFIGURATION) on endpoint 0): a HID boot keyboard or mouse, a hub interface
//    (both DeskUsbReasons.Class), an isochronous endpoint or an audio/video interface (DeskUsbReasons.Isochronous);
//  - in any HID report descriptor (GET_DESCRIPTOR(REPORT)): a collection that is a keyboard, a mouse or a keypad (Generic Desktop 0x02/0x06/0x07, DeskUsbReasons.Class) - a HID keyboard
//    without the boot interface is found here;
//  - a HID interface (or a report descriptor asked for) in a device the viewer did not offer as HID (class 3): the question at the PC would have said nothing of input (Class);
//  - SET_CONFIGURATION of a configuration whose complete descriptor was not checked (DeskUsbReasons.BadOffer), and any isochronous transfer at all (DeskUsbReasons.Isochronous).
// Every answer to those descriptor requests is held back whole and checked whenever it carries data, whatever its status says; what does not pass never reaches the host's controller.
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

    // The most a held descriptor answer may be (wLength is 16 bits).
    public const int MaxDescriptor = 0xFFFF;

    private readonly object _gate = new();
    private readonly int? _offeredClass;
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
        Device,
        Configuration,
        OtherSpeed,
        Report,
    }

    private readonly record struct Submitted(bool In, int Length, Kind Kind);

    private sealed class Side
    {
        // Bytes that came but are not decided yet: a part of a header, or a held answer that is not complete.
        public byte[] Rest = [];

        // Bytes of the message at hand that pass through as they come (transfer data).
        public long Pass;
    }

    // offeredClass: the class the viewer offered the device with (screen.usb.offer); HID in a device not offered as HID is blocked. Null: not known (no such check).
    public UsbIpFilter(int? offeredClass = null) => _offeredClass = offeredClass;

    // The bus id the host's controller asked for (OP_REQ_IMPORT), and the device the viewer's server answered with.
    public string? RequestedBusId { get; private set; }

    public UsbIpDevice? Device { get; private set; }

    // A HID interface that is no boot keyboard or mouse (a security key, a dongle) was seen in a configuration that was let through (only possible when the device was offered as HID).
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

                    kind = direction == 1 ? Held(setup) : Kind.Other;
                    if (kind != Kind.Other && length > MaxDescriptor)
                    {
                        return UsbIpVerdict.Broke("A descriptor request of the host's controller asks for more than 64 KB.");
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
                if (submitted.Kind != Kind.Other && submitted.In)
                {
                    // A descriptor: held back whole until it is checked - whenever it carries bytes, whatever its status says (a host may read them anyway).
                    if (input.Length < HeaderBytes + payload)
                    {
                        return UsbIpVerdict.Go;
                    }

                    if (actual > 0 && Check(submitted.Kind, input.Slice(HeaderBytes, actual), status == 0) is { } blocked)
                    {
                        return blocked;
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

    // Which answer of endpoint 0 is held back and checked: GET_DESCRIPTOR (bRequest 6, IN) of the device (1), a configuration (2), the other speed's configuration (7) - standard requests -,
    // and of a HID report (0x22), standard or class.
    private static Kind Held(ReadOnlySpan<byte> setup)
    {
        if ((setup[0] & 0x80) == 0 || setup[1] != 0x06)
        {
            return Kind.Other;
        }

        var type = setup[0] & 0x60;
        return setup[3] switch
        {
            0x01 when type == 0 => Kind.Device,
            0x02 when type == 0 => Kind.Configuration,
            0x07 when type == 0 => Kind.OtherSpeed,
            0x22 when type is 0x00 or 0x20 => Kind.Report,
            _ => Kind.Other,
        };
    }

    // The check of one held answer (`data` = its actual bytes); null = it may go. `ok`: the device said the transfer succeeded (only then does a configuration count as checked).
    private UsbIpVerdict? Check(Kind kind, ReadOnlySpan<byte> data, bool ok)
    {
        switch (kind)
        {
            case Kind.Device:
                return CheckDevice(data) is { } reason ? UsbIpVerdict.Block(reason)
                    : data.Length > 4 && data[4] == DeskUsbClasses.Hid && !OfferedAsHid ? UsbIpVerdict.Block(DeskUsbReasons.Class)
                    : null;

            case Kind.Configuration:
            case Kind.OtherSpeed:
                var check = CheckConfiguration(data, kind == Kind.Configuration ? (byte)0x02 : (byte)0x07);
                if (check.Blocked is { } blocked)
                {
                    return UsbIpVerdict.Block(blocked);
                }

                if (check.OtherHid && !OfferedAsHid)
                {
                    // A HID interface in a device the viewer did not offer as one: the person at the PC was not told it may be an input device.
                    return UsbIpVerdict.Block(DeskUsbReasons.Class);
                }

                SawOtherHid |= check.OtherHid;
                if (kind == Kind.Configuration && check.Complete && ok)
                {
                    _checked.Add(check.Value);
                }

                return null;

            case Kind.Report:
                return !OfferedAsHid ? UsbIpVerdict.Block(DeskUsbReasons.Class) : CheckReport(data) is { } why ? UsbIpVerdict.Block(why) : null;
        }

        return null;
    }

    private bool OfferedAsHid => _offeredClass is null or DeskUsbClasses.Hid;

    // number_of_packets: -1 (0xffffffff) or 0 for a transfer that is not isochronous; 1..1024 iso packets; anything else -1 (broken).
    private static int Packets(int value) => value is -1 or 0 ? 0 : value is > 0 and <= MaxIsoPackets ? value : -1;

    private static string Text(ReadOnlySpan<byte> field)
    {
        var end = field.IndexOf((byte)0);
        return Encoding.ASCII.GetString(end < 0 ? field : field[..end]);
    }

    public readonly record struct ConfigurationCheck(string? Blocked, bool Complete, int Value, bool OtherHid);

    // One answer to GET_DESCRIPTOR(CONFIGURATION) (type 2) or GET_DESCRIPTOR(OTHER_SPEED_CONFIGURATION) (type 7): the configuration descriptor and what follows it (wTotalLength bytes when
    // complete, fewer when the host asked for fewer). Blocked: a HID boot keyboard/mouse or a hub interface (Class), an isochronous endpoint or an audio/video interface (Isochronous), a
    // descriptor that is not one - another type, an interface shorter than 9 bytes, an endpoint shorter than 7, more bytes than wTotalLength (BadOffer). Complete: all wTotalLength bytes came.
    public static ConfigurationCheck CheckConfiguration(ReadOnlySpan<byte> data, byte type = 0x02)
    {
        if (data.Length < 4)
        {
            // Too short to say anything (no interface in it): it may go, it counts for nothing.
            return new ConfigurationCheck(data.Length >= 2 && data[1] != type ? DeskUsbReasons.BadOffer : null, false, 0, false);
        }

        var total = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
        if (data[1] != type || data[0] < 9 || total < 9 || data.Length > total)
        {
            return new ConfigurationCheck(DeskUsbReasons.BadOffer, false, 0, false);
        }

        var complete = data.Length == total;
        var limit = data.Length;
        var otherHid = false;
        var iso = false;
        var media = false;
        for (var offset = 0; offset + 2 <= limit;)
        {
            int length = data[offset];
            var kind = data[offset + 1];
            if (length < 2 || (kind == 0x04 && length < 9) || (kind == 0x05 && length < 7))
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

            if (kind == 0x04)
            {
                int cls = data[offset + 5], subClass = data[offset + 6], protocol = data[offset + 7];
                if (DeskUsbClasses.IsBootKeyboardOrMouse(cls, subClass, protocol) || cls == DeskUsbClasses.Hub)
                {
                    return new ConfigurationCheck(DeskUsbReasons.Class, false, 0, false);
                }

                media |= cls is DeskUsbClasses.Audio or DeskUsbClasses.Video or DeskUsbClasses.AudioVideo;
                otherHid |= cls == DeskUsbClasses.Hid;
            }
            else if (kind == 0x05 && (data[offset + 3] & 0x03) == 0x01)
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

    // One answer to GET_DESCRIPTOR(DEVICE) (not empty): 18 bytes, or the first of them (Windows asks for 8 first). A hub as device class (Class), audio/video (Isochronous), not a device
    // descriptor (BadOffer).
    public static string? CheckDevice(ReadOnlySpan<byte> data)
    {
        if (data.Length == 0)
        {
            return null;
        }

        if (data[0] != 18 || (data.Length >= 2 && data[1] != 0x01) || data.Length > 18)
        {
            return DeskUsbReasons.BadOffer;
        }

        return data.Length < 5 ? null : data[4] switch
        {
            DeskUsbClasses.Hub => DeskUsbReasons.Class,
            DeskUsbClasses.Audio or DeskUsbClasses.Video or DeskUsbClasses.AudioVideo => DeskUsbReasons.Isochronous,
            _ => null,
        };
    }

    // How deep collections and Push items may go, how many usages one main item may have.
    private const int MaxReportDepth = 32;
    private const int MaxReportUsages = 1024;

    private readonly record struct ReportUsage(uint Value, bool Extended, uint Page);

    // One HID report descriptor (GET_DESCRIPTOR(REPORT)). Class: a collection is a keyboard, a mouse or a keypad (Generic Desktop usage 0x02, 0x06, 0x07) - by a Usage, an extended Usage (4 bytes,
    // its own page) or a Usage Minimum/Maximum range that covers one; the usage page counts as it was at the Usage item and as it is at the Collection, either is enough. BadOffer: the items do
    // not add up (an item that runs past the end, End Collection without a collection, collections left open, Pop without Push, a reserved item, too deep, too many usages). Long items are skipped.
    public static string? CheckReport(ReadOnlySpan<byte> data)
    {
        var page = 0u;
        var pages = new Stack<uint>();
        var usages = new List<ReportUsage>();
        var ranges = new List<(ReportUsage Min, ReportUsage Max)>();
        ReportUsage? minimum = null;
        var depth = 0;
        for (var offset = 0; offset < data.Length;)
        {
            var prefix = data[offset];
            if (prefix == 0xFE)
            {
                // A long item: bDataSize, bLongItemTag, then the data.
                if (offset + 3 > data.Length || offset + 3 + data[offset + 1] > data.Length)
                {
                    return DeskUsbReasons.BadOffer;
                }

                offset += 3 + data[offset + 1];
                continue;
            }

            var size = (prefix & 3) == 3 ? 4 : prefix & 3;
            if (offset + 1 + size > data.Length)
            {
                return DeskUsbReasons.BadOffer;
            }

            var value = 0u;
            for (var index = 0; index < size; index++)
            {
                value |= (uint)data[offset + 1 + index] << (8 * index);
            }

            offset += 1 + size;
            var tag = prefix >> 4;
            switch ((prefix >> 2) & 3)
            {
                case 0:
                    // Main items: Input 8, Output 9, Collection 0xA, Feature 0xB, End Collection 0xC.
                    if (tag == 0xA)
                    {
                        foreach (var usage in usages)
                        {
                            if (IsInput(usage, page))
                            {
                                return DeskUsbReasons.Class;
                            }
                        }

                        foreach (var (low, high) in ranges)
                        {
                            if (Covers(low, high, page))
                            {
                                return DeskUsbReasons.Class;
                            }
                        }

                        if (++depth > MaxReportDepth)
                        {
                            return DeskUsbReasons.BadOffer;
                        }
                    }
                    else if (tag == 0xC)
                    {
                        if (--depth < 0)
                        {
                            return DeskUsbReasons.BadOffer;
                        }
                    }
                    else if (tag is not (0x8 or 0x9 or 0xB))
                    {
                        return DeskUsbReasons.BadOffer;
                    }

                    usages.Clear();
                    ranges.Clear();
                    minimum = null;
                    break;

                case 1:
                    // Global items: Usage Page 0, Push 0xA, Pop 0xB (the others do not matter here).
                    if (tag == 0x0)
                    {
                        if (value > 0xFFFF)
                        {
                            return DeskUsbReasons.BadOffer;
                        }

                        page = value;
                    }
                    else if (tag == 0xA)
                    {
                        if (pages.Count >= MaxReportDepth)
                        {
                            return DeskUsbReasons.BadOffer;
                        }

                        pages.Push(page);
                    }
                    else if (tag == 0xB && !pages.TryPop(out page))
                    {
                        return DeskUsbReasons.BadOffer;
                    }

                    break;

                case 2:
                    // Local items: Usage 0, Usage Minimum 1, Usage Maximum 2.
                    var item = new ReportUsage(value, size == 4, page);
                    if (usages.Count + ranges.Count >= MaxReportUsages)
                    {
                        return DeskUsbReasons.BadOffer;
                    }

                    if (tag == 0x0)
                    {
                        usages.Add(item);
                    }
                    else if (tag == 0x1)
                    {
                        minimum = item;
                    }
                    else if (tag == 0x2 && minimum is { } low)
                    {
                        ranges.Add((low, item));
                        minimum = null;
                    }

                    break;

                default:
                    return DeskUsbReasons.BadOffer;
            }
        }

        return depth == 0 ? null : DeskUsbReasons.BadOffer;
    }

    private static bool IsInputUsage(uint page, uint id) => page == 0x01 && id is 0x02 or 0x06 or 0x07;

    private static bool IsInput(ReportUsage usage, uint pageNow) => usage.Extended
        ? IsInputUsage(usage.Value >> 16, usage.Value & 0xFFFF)
        : IsInputUsage(usage.Page, usage.Value) || IsInputUsage(pageNow, usage.Value);

    // A range [min, max] (each extended or on a page) that holds Generic Desktop 0x02, 0x06 or 0x07.
    private static bool Covers(ReportUsage min, ReportUsage max, uint pageNow)
    {
        foreach (var page in (uint[])[min.Page, pageNow])
        {
            var low = min.Extended ? min.Value : (page << 16) | min.Value;
            var high = max.Extended ? max.Value : (page << 16) | max.Value;
            foreach (var id in (uint[])[0x02, 0x06, 0x07])
            {
                var full = 0x0001_0000u | id;
                if (low <= full && full <= high)
                {
                    return true;
                }
            }
        }

        return false;
    }
}
