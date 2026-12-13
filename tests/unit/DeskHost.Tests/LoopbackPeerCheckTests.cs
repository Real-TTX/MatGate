using System.Net;
using System.Net.Sockets;
using Matgate.Agent.Desk;
using Xunit;

namespace Matgate.DeskHost.Tests;

// The Windows check of the USB bridge against the real TCP table (GetExtendedTcpTable): a connection a program makes from user mode belongs to that program, not to the System process (PID 4)
// the controller's kernel-mode socket belongs to - so the bridge would close it.
public sealed class LoopbackPeerCheckTests
{
    [Fact]
    public async Task The_windows_check_finds_a_user_mode_connection_with_this_process_and_refuses_it()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Same(LoopbackPeerCheck.Anyone, LoopbackPeerCheck.ForThisSystem);
            return;
        }

        Assert.IsType<WindowsKernelPeerCheck>(LoopbackPeerCheck.ForThisSystem);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start(1);
        try
        {
            using var client = new TcpClient();
            var accepting = listener.AcceptTcpClientAsync();
            await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
            using var accepted = await accepting.WaitAsync(TimeSpan.FromSeconds(10));
            var remote = (IPEndPoint)accepted.Client.RemoteEndPoint!;
            var local = (IPEndPoint)accepted.Client.LocalEndPoint!;
            // The client is a dual-mode socket: its own end reads ::ffff:127.0.0.1, the check maps that as well.
            var clientEnd = (IPEndPoint)client.Client.LocalEndPoint!;
            Assert.Equal(remote.Port, clientEnd.Port);
            Assert.Equal(Environment.ProcessId, WindowsKernelPeerCheck.OwningPid(clientEnd, local));

            // The connecting end's row (local = the accepted connection's remote end) and the bridge's own row both belong to this process.
            Assert.Equal(Environment.ProcessId, WindowsKernelPeerCheck.OwningPid(remote, local));
            Assert.Equal(Environment.ProcessId, WindowsKernelPeerCheck.OwningPid(local, remote));
            Assert.NotEqual(WindowsKernelPeerCheck.SystemPid, Environment.ProcessId);
            Assert.False(new WindowsKernelPeerCheck().IsController(remote, local));

            // A connection that is not in the table (a port nobody uses with this one) is not the controller's either.
            Assert.Null(WindowsKernelPeerCheck.OwningPid(new IPEndPoint(IPAddress.Loopback, 1), local));
            Assert.False(new WindowsKernelPeerCheck().IsController(new IPEndPoint(IPAddress.Loopback, 1), local));
        }
        finally
        {
            listener.Stop();
        }
    }
}
