using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace Matgate.Agent.Desk;

// Who may talk on the loopback bridge of a USB device (DeskUsb): the bridge listens on 127.0.0.1, so any program of this PC could connect before the virtual host controller does and speak
// USB/IP to the viewer's device. The check is asked for every accepted connection; a connection it refuses is closed and the bridge keeps listening.
public interface ILoopbackPeerCheck
{
    // `remote` = the other end of the accepted connection (127.0.0.1:<its port>), `local` = the bridge's end (127.0.0.1:<listener port>). True = this is the controller's connection.
    bool IsController(IPEndPoint remote, IPEndPoint local);
}

public static class LoopbackPeerCheck
{
    // Takes every connection - for tests with a fake controller, and for systems without a controller (USB attaching is Windows-only).
    public static readonly ILoopbackPeerCheck Anyone = new AnyonePeerCheck();

    // What DeskUsb uses unless told otherwise: on Windows only a kernel-mode socket (WindowsKernelPeerCheck), elsewhere anyone.
    public static ILoopbackPeerCheck ForThisSystem => OperatingSystem.IsWindows() ? new WindowsKernelPeerCheck() : Anyone;

    private sealed class AnyonePeerCheck : ILoopbackPeerCheck
    {
        public bool IsController(IPEndPoint remote, IPEndPoint local) => true;
    }
}

// Windows: usbip-win2's controller (drivers/ude, vhci_ioctl.cpp) opens its connection in kernel mode through Winsock Kernel - WskSocket with OwningProcess = NULL ("the current process") from
// a WDF work item, i.e. a system worker thread of the System process. Such a socket shows up in the TCP table with owning PID 4. A program of this PC cannot open a socket owned by PID 4 from
// user mode, so the connection is the controller's exactly when the row of its end (local = `remote`, remote = `local`) belongs to PID 4. No row (it is gone already) = not the controller.
public sealed class WindowsKernelPeerCheck : ILoopbackPeerCheck
{
    // The System process.
    public const int SystemPid = 4;

    public bool IsController(IPEndPoint remote, IPEndPoint local) => OwningPid(remote, local) == SystemPid;

    // The owning process of the TCP connection whose local end is `connectionLocal` and remote end is `connectionRemote` (IPv4), null when there is none. Windows only.
    public static int? OwningPid(IPEndPoint connectionLocal, IPEndPoint connectionRemote)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("The TCP table is read on Windows only.");
        }

        // A dual-mode socket names an IPv4 end as ::ffff:a.b.c.d; the table of AF_INET has it as a.b.c.d.
        var localIp = connectionLocal.Address.IsIPv4MappedToIPv6 ? connectionLocal.Address.MapToIPv4() : connectionLocal.Address;
        var remoteIp = connectionRemote.Address.IsIPv4MappedToIPv6 ? connectionRemote.Address.MapToIPv4() : connectionRemote.Address;
        if (localIp.AddressFamily != AddressFamily.InterNetwork || remoteIp.AddressFamily != AddressFamily.InterNetwork)
        {
            return null;
        }

        var localAddress = BitConverter.ToUInt32(localIp.GetAddressBytes());
        var remoteAddress = BitConverter.ToUInt32(remoteIp.GetAddressBytes());
        var size = 0;
        for (var attempt = 0; attempt < 8; attempt++)
        {
            var result = GetExtendedTcpTable(IntPtr.Zero, ref size, false, AfInet, TcpTableOwnerPidAll, 0);
            if (result != ErrorInsufficientBuffer && result != NoError)
            {
                throw new InvalidOperationException($"GetExtendedTcpTable failed ({result}).");
            }

            // Room for connections that come up between the two calls.
            size += 16 * RowBytes;
            var table = Marshal.AllocHGlobal(size);
            try
            {
                result = GetExtendedTcpTable(table, ref size, false, AfInet, TcpTableOwnerPidAll, 0);
                if (result == ErrorInsufficientBuffer)
                {
                    continue;
                }

                if (result != NoError)
                {
                    throw new InvalidOperationException($"GetExtendedTcpTable failed ({result}).");
                }

                var entries = Marshal.ReadInt32(table);
                for (var index = 0; index < entries; index++)
                {
                    // MIB_TCPROW_OWNER_PID: dwState, dwLocalAddr, dwLocalPort, dwRemoteAddr, dwRemotePort, dwOwningPid; addresses as in_addr, ports in network order in the low 16 bits.
                    var row = table + 4 + index * RowBytes;
                    if ((uint)Marshal.ReadInt32(row, 4) == localAddress && Port(Marshal.ReadInt32(row, 8)) == connectionLocal.Port
                        && (uint)Marshal.ReadInt32(row, 12) == remoteAddress && Port(Marshal.ReadInt32(row, 16)) == connectionRemote.Port)
                    {
                        return Marshal.ReadInt32(row, 20);
                    }
                }

                return null;
            }
            finally
            {
                Marshal.FreeHGlobal(table);
            }
        }

        throw new InvalidOperationException("GetExtendedTcpTable: the table kept growing.");
    }

    private static int Port(int value) => ((value & 0xFF) << 8) | ((value >> 8) & 0xFF);

    private const int AfInet = 2;

    private const int TcpTableOwnerPidAll = 5;

    private const int RowBytes = 24;

    private const uint NoError = 0;

    private const uint ErrorInsufficientBuffer = 122;

    [DllImport("iphlpapi.dll")]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, [MarshalAs(UnmanagedType.Bool)] bool order, int addressFamily, int tableClass, uint reserved);
}
