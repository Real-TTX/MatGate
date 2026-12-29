using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Matgate.Agent;
using Matgate.Models;
using Matgate.Services;
using Xunit;

namespace Matgate.Access.Tests;

// The agents for an app (/app/api/agent, agents=1 in the library, protocol "agent" when creating), against a MatGate on a listener of its own and an
// agent played by the test: who sees and opens what, that the token goes in and never comes out, and that an agent without an address connects itself.
public sealed class AppAgentTests : IAsyncLifetime
{
    private const string AgentToken = "ein-langes-token-des-agenten-123456";
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    private readonly MatgateUser _anna = new() { UserName = "anna", CanCreateServers = true };
    private readonly MatgateUser _bernd = new() { UserName = "bernd" };
    private readonly ServerEndpoint _pc = new() { Name = "Büro-PC", Protocol = ServerProtocol.Agent, Host = "", Port = 7488, Password = AgentToken, FolderName = "Lab" };
    private readonly ServerEndpoint _rdp = new() { Name = "PC", Protocol = ServerProtocol.Rdp, Host = "pc", Port = 3389 };
    private AppFilesHost _host = null!;

    public async Task InitializeAsync()
    {
        _host = await AppFilesHost.StartAsync();
        await _host.Store.UpdateUsersAsync(users => users.AddRange([_anna, _bernd]));
        await _host.Store.UpdateServersAsync(servers => servers.AddRange([_pc, _rdp]));
        await GrantAsync(_anna, AccessLevel.Connect);
    }

    public async Task DisposeAsync() => await _host.DisposeAsync();

    private Task GrantAsync(MatgateUser user, AccessLevel level) => _host.Store.UpdateGrantsAsync(grants =>
    {
        grants.RemoveAll(grant => grant.PrincipalId == user.Id);
        grants.AddRange(new[] { _pc, _rdp }.Select(server => new AccessGrant { TargetKind = AccessTargetKind.Server, TargetId = server.Id, PrincipalKind = AccessPrincipalKind.User, PrincipalId = user.Id, Level = level }));
    });

    private async Task<(int Status, JsonNode? Body, string Text)> SendAsync(HttpMethod method, string path, string token, object? body = null)
    {
        using var request = AppFilesHost.Request(method, path, token, body: body);
        using var response = await _host.Http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return ((int)response.StatusCode, text.StartsWith('{') ? JsonNode.Parse(text) : null, text);
    }

    private async Task<string[]> ServicesAsync(string token) =>
        [.. (await SendAsync(HttpMethod.Get, "/app/api/agent/" + _pc.Id, token)).Body!["services"]!.AsArray().Select(service => service!["kind"]!.GetValue<string>() + ":" + service["id"]!.GetValue<string>() + (service["watchOnly"]!.GetValue<bool>() ? ":watch" : ""))];

    private async Task<int> RefusedAsync(string path, string token)
    {
        var refused = await Assert.ThrowsAsync<WebSocketException>(() => _host.SocketAsync(path, token));
        return int.Parse(System.Text.RegularExpressions.Regex.Match(refused.Message, "[0-9]{3}").Value, System.Globalization.CultureInfo.InvariantCulture);
    }

    [Fact]
    public async Task Agents_are_only_in_the_library_of_an_app_that_asks_for_them_and_never_with_their_token()
    {
        var token = _host.Token(_anna, "thixgate");
        var before = await SendAsync(HttpMethod.Get, "/app/api/library", token);
        Assert.Equal(["rdp"], before.Body!["connections"]!.AsArray().Select(item => item!["protocol"]!.GetValue<string>()));
        Assert.Empty(before.Body["folders"]!.AsArray());

        var after = await SendAsync(HttpMethod.Get, "/app/api/library?agents=1", token);
        var agent = after.Body!["connections"]!.AsArray().Single(item => item!["protocol"]!.GetValue<string>() == "agent")!;
        Assert.Equal((_pc.Id, "Büro-PC", "", true, "Connect"), (agent["id"]!.GetValue<Guid>(), agent["name"]!.GetValue<string>(), agent["host"]!.GetValue<string>(), agent["hasPassword"]!.GetValue<bool>(), agent["level"]!.GetValue<string>()));
        Assert.DoesNotContain(AgentToken, after.Text, StringComparison.Ordinal);
        Assert.NotEqual(before.Body["revision"]!.GetValue<string>(), after.Body["revision"]!.GetValue<string>());

        // Somebody it is not shared with gets nothing of it.
        Assert.Empty((await SendAsync(HttpMethod.Get, "/app/api/library?agents=1", _host.Token(_bernd, "thixgate"))).Body!["connections"]!.AsArray());
        Assert.Contains("agent", (await SendAsync(HttpMethod.Get, "/app/api/me", token)).Body!["features"]!.AsArray().Select(feature => feature!.GetValue<string>()));
    }

    [Fact]
    public async Task What_an_agent_offers_follows_the_rights_of_the_user()
    {
        var token = _host.Token(_anna, "thixgate");
        var offline = await SendAsync(HttpMethod.Get, "/app/api/agent/" + _pc.Id, token);
        Assert.Equal((200, false, "notConnected"), (offline.Status, offline.Body!["online"]!.GetValue<bool>(), offline.Body["offline"]!.GetValue<string>()));

        await using var agent = await FakeAgent.AttachAsync(_host, _pc.Id, AgentToken);
        var online = await SendAsync(HttpMethod.Get, "/app/api/agent/" + _pc.Id, token);
        Assert.Equal((true, "BUERO-PC", "win-x64"), (online.Body!["online"]!.GetValue<bool>(), online.Body["machine"]!.GetValue<string>(), online.Body["platform"]!.GetValue<string>()));
        Assert.DoesNotContain(AgentToken, online.Text, StringComparison.Ordinal);
        Assert.Equal(["screen:screen", "files:files", "terminal:powershell", "terminal:claude"], await ServicesAsync(token));

        // Only to watch: the screen, and nothing that could change the machine.
        await GrantAsync(_anna, AccessLevel.ReadOnly);
        Assert.Equal(["screen:screen:watch"], await ServicesAsync(token));

        // Confined to a folder: its files, no screen and no terminal - those could do more than the rule allows.
        await GrantAsync(_anna, AccessLevel.Connect);
        await _host.Store.UpdateUsersAsync(users => users.Single(user => user.Id == _anna.Id).FileAccessRules = [new FileAccessRule { ServerId = _pc.Id, SubPath = "/Home" }]);
        Assert.Equal(["files:files"], await ServicesAsync(token));
        Assert.Equal(403, await RefusedAsync($"/app/api/agent/{_pc.Id}/screen", token));
        Assert.Equal(403, await RefusedAsync($"/app/api/agent/{_pc.Id}/terminal?plugin=powershell&session=test-terminal-1", token));

        var foreign = _host.Token(_bernd, "thixgate");
        Assert.Equal(404, (await SendAsync(HttpMethod.Get, "/app/api/agent/" + _pc.Id, foreign)).Status);
        Assert.Equal(404, (await SendAsync(HttpMethod.Get, "/app/api/agent/" + _rdp.Id, token)).Status);
        Assert.Equal(401, (await SendAsync(HttpMethod.Get, "/app/api/agent/" + _pc.Id, "mgd_falsch")).Status);
        Assert.Equal(404, await RefusedAsync($"/app/api/agent/{_pc.Id}/screen", foreign));
    }

    [Fact]
    public async Task The_screen_comes_in_the_apps_picture_and_input_goes_back()
    {
        await using var agent = await FakeAgent.AttachAsync(_host, _pc.Id, AgentToken);
        using var app = await _host.SocketAsync($"/app/api/agent/{_pc.Id}/screen?picture=h264&quality=low", _host.Token(_anna, "thixgate"));

        var open = await agent.NextAsync("screen.open");
        Assert.Equal(("h264", "low", "native"), (open.Text("picture"), open.Text("quality"), open.Text("resolution")));
        var ready = await NextAsync(app, "screen.ready");
        Assert.Equal((open.Text("session"), false, true), (ready.Text("session"), ready.Bool("watchOnly", true), ready.Bool("clipFetch")));

        // The agent's pictures arrive as they are, and what the app presses reaches the agent - for its own session, whatever it says.
        await agent.SendAsync("screen.video", new JsonObject { ["session"] = open.Text("session"), ["seq"] = 1 }, [1, 2, 3]);
        Assert.Equal([1, 2, 3], (await NextAsync(app, "screen.video")).Payload.ToArray());
        await AgentWire.SendAsync(app, new AgentFrame { Kind = "evt", Op = "screen.input", Data = new JsonObject { ["t"] = "m", ["session"] = "eine-andere-sitzung" } }, CancellationToken.None);
        Assert.Equal(open.Text("session"), (await agent.NextAsync("screen.input")).Text("session"));

        await app.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None);
        Assert.Equal(open.Text("session"), (await agent.NextAsync("screen.close")).Text("session"));
    }

    [Fact]
    public async Task Watching_only_passes_no_input()
    {
        await GrantAsync(_anna, AccessLevel.ReadOnly);
        await using var agent = await FakeAgent.AttachAsync(_host, _pc.Id, AgentToken);
        using var app = await _host.SocketAsync($"/app/api/agent/{_pc.Id}/screen", _host.Token(_anna, "thixgate"));
        Assert.Equal("tiles", (await agent.NextAsync("screen.open")).Text("picture"));
        var ready = await NextAsync(app, "screen.ready");
        Assert.Equal((true, false), (ready.Bool("watchOnly"), ready.Bool("clipFetch", true)));

        await AgentWire.SendAsync(app, new AgentFrame { Kind = "evt", Op = "screen.input", Data = new JsonObject { ["t"] = "k" } }, CancellationToken.None);
        await AgentWire.SendAsync(app, new AgentFrame { Kind = "evt", Op = "screen.ack", Data = new JsonObject { ["seq"] = 7 } }, CancellationToken.None);
        // The key never arrives: the next thing the agent hears is the acknowledgement.
        Assert.Equal("screen.ack", (await agent.NextAsync()).Op);
        Assert.Equal(404, (await SendAsync(HttpMethod.Get, $"/app/api/files/{_pc.Id}/list", _host.Token(_anna, "thixgate"))).Status);
    }

    [Fact]
    public async Task A_terminal_opens_takes_keys_and_can_be_found_again()
    {
        await using var agent = await FakeAgent.AttachAsync(_host, _pc.Id, AgentToken);
        var token = _host.Token(_anna, "thixgate");
        Assert.Equal(400, await RefusedAsync($"/app/api/agent/{_pc.Id}/terminal?plugin=powershell&session=x", token));

        using var app = await _host.SocketAsync($"/app/api/agent/{_pc.Id}/terminal?plugin=powershell&session=test-terminal-1&cols=90&rows=30", token);
        var open = await agent.NextAsync("pty.open");
        Assert.Equal(("powershell", "test-terminal-1", 90, 30), (open.Text("plugin"), open.Text("session"), open.Int("cols"), open.Int("rows")));
        Assert.Equal("ready", JsonNode.Parse((await TextAsync(app)).Text)!["type"]!.GetValue<string>());

        await app.SendAsync(Encoding.UTF8.GetBytes("dir\r"), WebSocketMessageType.Binary, true, CancellationToken.None);
        Assert.Equal("dir\r", Encoding.UTF8.GetString((await agent.NextAsync("pty.input")).Payload.Span));
        await agent.SendAsync("pty.data", new JsonObject { ["session"] = "test-terminal-1" }, Encoding.UTF8.GetBytes("C:\\>"));
        Assert.Equal(("C:\\>", WebSocketMessageType.Binary), await TextAsync(app));

        // The app goes: the program is let go, not ended.
        await app.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None);
        Assert.Equal("test-terminal-1", (await agent.NextAsync("pty.detach")).Text("session"));

        using var unknown = await _host.SocketAsync($"/app/api/agent/{_pc.Id}/terminal?plugin=cmd&session=test-terminal-2", token);
        Assert.Equal("error", JsonNode.Parse((await TextAsync(unknown)).Text)!["type"]!.GetValue<string>());
    }

    [Fact]
    public async Task Its_files_are_the_file_managers()
    {
        await using var agent = await FakeAgent.AttachAsync(_host, _pc.Id, AgentToken);
        var listing = await SendAsync(HttpMethod.Get, $"/app/api/files/{_pc.Id}/list?path=/", _host.Token(_anna, "thixgate"));
        Assert.Equal(200, listing.Status);
        Assert.Contains("Home", listing.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_app_creates_an_agent_without_an_address_and_that_agent_connects_itself()
    {
        var token = _host.Token(_anna, "thixgate");
        const string secret = "neues-token-fuer-diesen-pc-0123456789";
        foreach (var (password, error) in new[] { ((string?)null, "required"), ("", "required"), ("kurz", "invalid") })
        {
            var refused = await SendAsync(HttpMethod.Post, "/app/api/connections", token, new { name = "ANNA-PC", protocol = "agent", password });
            Assert.Equal((400, "password", error), (refused.Status, refused.Body!["field"]!.GetValue<string>(), refused.Body["error"]!.GetValue<string>()));
        }

        var created = await SendAsync(HttpMethod.Post, "/app/api/connections", token, new { name = "ANNA-PC", protocol = "agent", password = secret });
        Assert.Equal(201, created.Status);
        Assert.DoesNotContain(secret, created.Text, StringComparison.Ordinal);
        var id = created.Body!["id"]!.GetValue<Guid>();
        var stored = (await _host.Store.FindServerByIdAsync(id))!;
        Assert.Equal((ServerProtocol.Agent, "", 7488, secret, _anna.Id), (stored.Protocol, stored.Host, stored.Port, stored.Password, stored.OwnerUserId));

        await using (await FakeAgent.AttachAsync(_host, id, secret))
        {
            Assert.True((await SendAsync(HttpMethod.Get, "/app/api/agent/" + id, token)).Body!["online"]!.GetValue<bool>());

            // Deleting the connection lets the agent go, and its token opens nothing any more.
            Assert.Equal(204, (await SendAsync(HttpMethod.Delete, "/app/api/connections/" + id, token)).Status);
            Assert.False(_host.Agents.IsAttached(id));
        }

        Assert.Equal(401, await RefusedAsync("/api/agent/attach", secret));
        Assert.DoesNotContain(secret, string.Join('\n', _host.Log.Lines), StringComparison.Ordinal);

        // Creating takes the right to create, as in the connection form.
        Assert.Equal(403, (await SendAsync(HttpMethod.Post, "/app/api/connections", _host.Token(_bernd, "thixgate"), new { name = "B", protocol = "agent", password = secret })).Status);
    }

    private static async Task<AgentFrame> NextAsync(ClientWebSocket socket, string op)
    {
        using var timeout = new CancellationTokenSource(Wait);
        while (await AgentWire.ReceiveAsync(socket, timeout.Token) is { } frame)
        {
            if (frame.Op == op)
            {
                return frame;
            }
        }

        throw new InvalidOperationException("The socket closed before " + op + ".");
    }

    private static async Task<(string Text, WebSocketMessageType Type)> TextAsync(ClientWebSocket socket)
    {
        using var timeout = new CancellationTokenSource(Wait);
        var buffer = new byte[64 * 1024];
        var received = await socket.ReceiveAsync(buffer, timeout.Token);
        return (Encoding.UTF8.GetString(buffer, 0, received.Count), received.MessageType);
    }

    // An agent as MatGate sees one: it connects itself with its token, says what it is and answers every request.
    private sealed class FakeAgent(ClientWebSocket socket) : IAsyncDisposable
    {
        private readonly System.Threading.Channels.Channel<AgentFrame> _heard = System.Threading.Channels.Channel.CreateUnbounded<AgentFrame>();
        private readonly SemaphoreSlim _sending = new(1, 1);

        public static async Task<FakeAgent> AttachAsync(AppFilesHost host, Guid server, string token)
        {
            var agent = new FakeAgent(await host.SocketAsync("/api/agent/attach", token));
            static JsonObject Plugin(string id, string kind) => new() { ["id"] = id, ["kind"] = kind, ["title"] = id, ["variants"] = new JsonArray() };
            // The terminals first: the order is MatGate's.
            await agent.SendAsync("hello", new JsonObject
            {
                ["name"] = "Büro-PC",
                ["machine"] = "BUERO-PC",
                ["os"] = "Windows 11",
                ["version"] = "0.28.0",
                ["platform"] = "win-x64",
                ["plugins"] = new JsonArray(Plugin("powershell", "terminal"), Plugin("files", "files"), Plugin("claude", "terminal"), Plugin("screen", "screen")),
            });
            _ = Task.Run(agent.ListenAsync);
            for (var tries = 0; !host.Agents.IsAttached(server); tries++)
            {
                Assert.True(tries < 200, "the agent did not attach");
                await Task.Delay(20);
            }

            return agent;
        }

        public async Task SendAsync(string op, JsonObject data, byte[]? payload = null) => await SendAsync(new AgentFrame { Kind = "evt", Op = op, Data = data, Payload = payload });

        // The next message with this name (null: the next of all but closing ones); answers were sent already.
        public async Task<AgentFrame> NextAsync(string? op = null)
        {
            using var timeout = new CancellationTokenSource(Wait);
            while (true)
            {
                var frame = await _heard.Reader.ReadAsync(timeout.Token);
                if (op is null || frame.Op == op)
                {
                    return frame;
                }
            }
        }

        private async Task SendAsync(AgentFrame frame)
        {
            await _sending.WaitAsync();
            try
            {
                await AgentWire.SendAsync(socket, frame, CancellationToken.None);
            }
            finally
            {
                _sending.Release();
            }
        }

        private async Task ListenAsync()
        {
            try
            {
                while (await AgentWire.ReceiveAsync(socket, CancellationToken.None) is { } frame)
                {
                    if (frame.Kind == "req")
                    {
                        await SendAsync(new AgentFrame { Id = frame.Id, Kind = "res", Op = frame.Op, Data = Answer(frame) });
                    }

                    _heard.Writer.TryWrite(frame);
                }
            }
            catch (Exception exception) when (exception is WebSocketException or ObjectDisposedException or InvalidOperationException)
            {
            }
        }

        private static JsonObject Answer(AgentFrame frame) => frame.Op switch
        {
            "files.list" => new JsonObject
            {
                ["path"] = "/",
                ["entries"] = new JsonArray(new JsonObject { ["name"] = "Home", ["path"] = "/Home", ["isDirectory"] = true, ["directory"] = true, ["size"] = 0 }),
            },
            "pty.open" => new JsonObject { ["session"] = frame.Text("session"), ["attached"] = false },
            _ => new JsonObject { ["width"] = 1920, ["height"] = 1080 },
        };

        public async ValueTask DisposeAsync()
        {
            socket.Abort();
            socket.Dispose();
            _sending.Dispose();
            await Task.CompletedTask;
        }
    }
}
