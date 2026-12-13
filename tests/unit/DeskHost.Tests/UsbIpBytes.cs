using System.Buffers.Binary;
using System.Text;

namespace Matgate.DeskHost.Tests;

// USB/IP messages built by hand (https://docs.kernel.org/usb/usbip_protocol.html): what a virtual host controller and a usbipd say to each other.
internal static class UsbIpBytes
{
    public static byte[] ImportRequest(string busId)
    {
        var bytes = new byte[40];
        BinaryPrimitives.WriteUInt16BigEndian(bytes, 0x0111);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2), 0x8003);
        Encoding.ASCII.GetBytes(busId).CopyTo(bytes, 8);
        return bytes;
    }

    public static byte[] ImportReply(string busId, int vid = 0x0781, int pid = 0x5567, int deviceClass = 0, uint status = 0)
    {
        if (status != 0)
        {
            var refused = new byte[8];
            BinaryPrimitives.WriteUInt16BigEndian(refused, 0x0111);
            BinaryPrimitives.WriteUInt16BigEndian(refused.AsSpan(2), 0x0003);
            BinaryPrimitives.WriteUInt32BigEndian(refused.AsSpan(4), status);
            return refused;
        }

        var bytes = new byte[320];
        BinaryPrimitives.WriteUInt16BigEndian(bytes, 0x0111);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2), 0x0003);
        Encoding.ASCII.GetBytes("/sys/devices/pci0000:00/usb1/" + busId).CopyTo(bytes, 8);
        Encoding.ASCII.GetBytes(busId).CopyTo(bytes, 8 + 256);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(296), 1);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(300), 2);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(304), 3);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(308), (ushort)vid);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(310), (ushort)pid);
        bytes[314] = (byte)deviceClass;
        bytes[317] = 1;
        bytes[318] = 1;
        bytes[319] = 1;
        return bytes;
    }

    // CMD_SUBMIT; `data` follows for an OUT transfer (direction 0), `iso` descriptors when packets > 0.
    public static byte[] Submit(uint seqnum, bool @in, int endpoint, int length, byte[]? setup = null, byte[]? data = null, int packets = -1)
    {
        var header = Header(1, seqnum, @in ? 1u : 0u, (uint)endpoint);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(24), length);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(32), packets);
        (setup ?? new byte[8]).CopyTo(header, 40);
        var iso = packets > 0 ? new byte[packets * 16] : [];
        return [.. header, .. data ?? [], .. iso];
    }

    public static byte[] Return(uint seqnum, byte[]? data = null, int actual = -1, int status = 0, int packets = -1)
    {
        var header = Header(3, seqnum, 0, 0);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(20), status);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(24), actual >= 0 ? actual : data?.Length ?? 0);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(32), packets);
        var iso = packets > 0 ? new byte[packets * 16] : [];
        return [.. header, .. data ?? [], .. iso];
    }

    public static byte[] Unlink(uint seqnum, uint victim)
    {
        var header = Header(2, seqnum, 0, 0);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(20), victim);
        return header;
    }

    public static byte[] UnlinkReturn(uint seqnum, int status)
    {
        var header = Header(4, seqnum, 0, 0);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(20), status);
        return header;
    }

    public static byte[] Header(uint command, uint seqnum, uint direction, uint endpoint)
    {
        var header = new byte[48];
        BinaryPrimitives.WriteUInt32BigEndian(header, command);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), seqnum);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(8), 0x00010002);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(12), direction);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(16), endpoint);
        return header;
    }

    // GET_DESCRIPTOR(CONFIGURATION, index 0) for `length` bytes; SET_CONFIGURATION(value).
    public static byte[] GetConfiguration(int length) => [0x80, 0x06, 0x00, 0x02, 0x00, 0x00, (byte)length, (byte)(length >> 8)];

    // GET_DESCRIPTOR of another kind: DEVICE (1), OTHER_SPEED_CONFIGURATION (7) as standard device requests, REPORT (0x22) to interface 0 (bmRequestType 0x81).
    public static byte[] GetDescriptor(int type, int length, int requestType = 0x80) => [(byte)requestType, 0x06, 0x00, (byte)type, 0x00, 0x00, (byte)length, (byte)(length >> 8)];

    public static byte[] GetReport(int length) => GetDescriptor(0x22, length, 0x81);

    // A device descriptor (18 bytes) of this class.
    public static byte[] DeviceDescriptor(int deviceClass = 0) => [18, 0x01, 0x00, 0x02, (byte)deviceClass, 0, 0, 64, 0x81, 0x07, 0x67, 0x55, 0x00, 0x01, 1, 2, 3, 1];

    // HID report descriptors: a keyboard without the boot interface (Generic Desktop / Keyboard), a mouse, a FIDO security key (page 0xF1D0).
    public static readonly byte[] KeyboardReport = [0x05, 0x01, 0x09, 0x06, 0xA1, 0x01, 0x05, 0x07, 0x19, 0xE0, 0x29, 0xE7, 0x15, 0x00, 0x25, 0x01, 0x75, 0x01, 0x95, 0x08, 0x81, 0x02, 0xC0];
    public static readonly byte[] MouseReport = [0x05, 0x01, 0x09, 0x02, 0xA1, 0x01, 0x09, 0x01, 0xA1, 0x00, 0x05, 0x09, 0x19, 0x01, 0x29, 0x03, 0x81, 0x02, 0xC0, 0xC0];
    public static readonly byte[] FidoReport = [0x06, 0xD0, 0xF1, 0x09, 0x01, 0xA1, 0x01, 0x09, 0x20, 0x15, 0x00, 0x26, 0xFF, 0x00, 0x75, 0x08, 0x95, 0x40, 0x81, 0x02, 0x09, 0x21, 0x91, 0x02, 0xC0];

    public static byte[] SetConfiguration(int value) => [0x00, 0x09, (byte)value, 0x00, 0x00, 0x00, 0x00, 0x00];

    public readonly record struct Interface(int Class, int SubClass, int Protocol, int[] EndpointAttributes);

    // A configuration descriptor with its interfaces and endpoints (wTotalLength filled in).
    public static byte[] Configuration(int value, params Interface[] interfaces)
    {
        var list = new List<byte> { 9, 0x02, 0, 0, (byte)interfaces.Length, (byte)value, 0, 0x80, 50 };
        var number = 0;
        foreach (var item in interfaces)
        {
            list.AddRange([9, 0x04, (byte)number++, 0, (byte)item.EndpointAttributes.Length, (byte)item.Class, (byte)item.SubClass, (byte)item.Protocol, 0]);
            if (item.Class == 0x03)
            {
                // A HID descriptor in between, as real devices have it.
                list.AddRange([9, 0x21, 0x11, 0x01, 0, 1, 0x22, 63, 0]);
            }

            var address = 1;
            foreach (var attributes in item.EndpointAttributes)
            {
                list.AddRange([7, 0x05, (byte)(address++ | 0x80), (byte)attributes, 0x00, 0x02, 0]);
            }
        }

        var bytes = list.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2), (ushort)bytes.Length);
        return bytes;
    }

    public static readonly Interface MassStorage = new(0x08, 0x06, 0x50, [0x02, 0x02]);
    public static readonly Interface Keyboard = new(0x03, 0x01, 0x01, [0x03]);
    public static readonly Interface Mouse = new(0x03, 0x01, 0x02, [0x03]);
    public static readonly Interface SecurityKey = new(0x03, 0x00, 0x00, [0x03, 0x03]);
    public static readonly Interface HubInterface = new(0x09, 0x00, 0x00, [0x03]);
    public static readonly Interface IsoVendor = new(0xFF, 0x00, 0x00, [0x02, 0x01]);
    public static readonly Interface AudioControl = new(0x01, 0x01, 0x00, []);
}
