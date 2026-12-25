using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using Matgate.Models;
using Matgate.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Matgate.Desk.Tests;

// What MatHub hands over (HandoffService) and the way through MatHub to a computer MatGate cannot reach (TunnelService, Relay).
public sealed class HandoffTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "matgate-handoff-" + Guid.NewGuid().ToString("N"));

    public HandoffTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static HandoffTicket Rdp(string? relay = null) => new() { Kind = HandoffTicket.RemoteDesktop, Name = "PC-1", Host = "10.1.2.3", UserName = "anna", Domain = "FIRMA", Relay = relay };

    [Fact]
    public void AKeyIsKeptAsAHashAndANewOneEndsTheOldOne()
    {
        var handoff = new HandoffService(Stores.DataStore(_folder));
        Assert.Null(handoff.Since);
        Assert.False(handoff.IsKey(""));
        var first = handoff.NewKey();
        Assert.True(handoff.IsKey(first));
        Assert.DoesNotContain(first, File.ReadAllText(Path.Combine(_folder, "handoff.json")), StringComparison.Ordinal);
        var second = handoff.NewKey();
        Assert.False(handoff.IsKey(first));
        Assert.True(new HandoffService(Stores.DataStore(_folder)).IsKey(second));
        handoff.RemoveKey();
        Assert.False(handoff.IsKey(second));
    }

    [Fact]
    public void ATicketIsGoodOnce()
    {
        var handoff = new HandoffService(Stores.DataStore(_folder));
        var code = handoff.Keep(Rdp())!;
        var server = handoff.Take(code)!.ToServer("");
        Assert.Equal(("10.1.2.3", 3389, "anna", "FIRMA"), (server.Host, server.Port, server.UserName, server.Domain));
        Assert.Null(handoff.Take(code));
    }

    [Theory]
    [InlineData("ssh", "PC-1", "10.1.2.3", null)]
    [InlineData("rdp", "", "10.1.2.3", null)]
    [InlineData("rdp", "PC-1", "", null)]
    [InlineData("rdp", "PC-1", "10.1.2.3", "http://hub.example.com/x")]
    [InlineData("help", "PC-1", "", null)]
    public void WhatMatGateDoesNotOpenIsRefused(string kind, string name, string host, string? relay) =>
        Assert.Null(new HandoffService(Stores.DataStore(_folder)).Keep(new HandoffTicket { Kind = kind, Name = name, Host = host, Relay = relay }));

    [Fact]
    public async Task AComputerThatDoesNotAnswerIsReachedThroughMatHub()
    {
        // MatHub's end: a WebSocket that says everything back
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var hub = builder.Build();
        hub.UseWebSockets();
        hub.Map("/tunnel", async context =>
        {
            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            var buffer = new byte[4096];
            while (await socket.ReceiveAsync(buffer, default) is { MessageType: WebSocketMessageType.Binary } got)
            {
                await socket.SendAsync(buffer.AsMemory(0, got.Count), WebSocketMessageType.Binary, got.EndOfMessage, default);
            }
        });
        await hub.StartAsync();
        var address = hub.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();

        // a port nobody listens on
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var closed = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        var data = Stores.DataStore(_folder);
        var tunnels = new TunnelService(null!, data, NullLogger<TunnelService>.Instance);
        var server = new ServerEndpoint { Name = "PC-1", Host = "127.0.0.1", Port = closed, Relay = address.Replace("http", "ws", StringComparison.Ordinal) + "/tunnel" };
        var routed = await tunnels.RouteAsync(server, default);
        Assert.NotEqual(closed, routed.Port);
        Assert.Equal(routed.Port, (await tunnels.RouteAsync(server, default)).Port);

        using var client = new TcpClient();
        await client.ConnectAsync(routed.Host, routed.Port);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes("hello"));
        var answer = new byte[5];
        await stream.ReadExactlyAsync(answer).AsTask().WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal("hello", Encoding.ASCII.GetString(answer));
    }

    [Fact]
    public async Task AComputerThatAnswersIsOpenedDirectly()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var tunnels = new TunnelService(null!, Stores.DataStore(_folder), NullLogger<TunnelService>.Instance);
        var routed = await tunnels.RouteAsync(new ServerEndpoint { Host = "127.0.0.1", Port = port, Relay = "ws://127.0.0.1:1/x" }, default);
        Assert.Equal(port, routed.Port);
        listener.Stop();
    }
}
