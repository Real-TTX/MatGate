using System.Text.Json.Nodes;
using Matgate.Agent;
using Matgate.Agent.Screen;
using Xunit;

namespace Matgate.DeskHost.Tests;

// A viewer that sends the flags of an input (d: down, e: extended) as something else than a JSON boolean - a number, a text: the screen drops that input and
// says so in the log instead of reading the flag as "false" (a key let go that is meant to be pressed) or ending; the inputs after it still arrive.
[Collection("agent log")]
public sealed class ScreenInputFlagTests
{
    private const string Session = "flag-session-1";

    private static AgentFrame Evt(string op, JsonObject data)
    {
        data["session"] = Session;
        return new AgentFrame { Kind = "evt", Op = op, Data = data };
    }

    [Fact]
    public async Task An_input_with_a_flag_that_is_no_boolean_is_dropped_and_logged_and_the_next_one_arrives()
    {
        var lines = new List<string>();
        var sink = AgentLog.Sink;
        AgentLog.Sink = line =>
        {
            lock (lines)
            {
                lines.Add(line);
            }
        };
        var screen = new ScreenPlugin(new AgentCoreConfig());
        var log = new FrameLog();
        try
        {
            await screen.OpenAsync(new AgentFrame { Id = 1, Kind = "req", Op = "screen.open", Data = new JsonObject { ["session"] = Session, ["picture"] = "tiles", ["quality"] = "auto" } }, log.SendAsync);

            screen.Event(Evt("screen.input", new JsonObject { ["t"] = "k", ["s"] = 0x1e, ["e"] = false, ["d"] = 1 }));
            screen.Event(Evt("screen.input", new JsonObject { ["t"] = "k", ["s"] = 0x1f, ["e"] = "yes", ["d"] = true }));
            screen.Event(Evt("screen.input", new JsonObject { ["t"] = "b", ["b"] = 0, ["d"] = new JsonObject() }));
            // Absent flags are fine (they read as false), and a good input after the broken ones still reaches the machine.
            screen.Event(Evt("screen.input", new JsonObject { ["t"] = "k", ["s"] = 0x20, ["d"] = true }));

            var reported = new List<string>();
            var deadline = DateTime.UtcNow + FrameLog.Wait;
            while (!reported.Contains("key 20 down") && DateTime.UtcNow < deadline)
            {
                reported.Add((await log.NextAsync("screen.debug")).Text("text") ?? "");
            }

            Assert.Contains("key 20 down", reported);
            Assert.DoesNotContain(reported, text => text.StartsWith("key 1e", StringComparison.Ordinal) || text.StartsWith("key 1f", StringComparison.Ordinal) || text.StartsWith("button", StringComparison.Ordinal));
            lock (lines)
            {
                Assert.Contains(lines, line => line.Contains("input 'k' dropped, its flag 'd' is no boolean (1)", StringComparison.Ordinal));
            }
        }
        finally
        {
            screen.Event(Evt("screen.close", new JsonObject()));
            AgentLog.Sink = sink;
        }
    }

    [Theory]
    [InlineData("{\"t\":\"k\",\"s\":30,\"e\":false,\"d\":true}", null)]
    [InlineData("{\"t\":\"k\",\"s\":30}", null)]
    [InlineData("{\"t\":\"k\",\"s\":30,\"d\":1}", "d")]
    [InlineData("{\"t\":\"k\",\"s\":30,\"d\":\"true\"}", "d")]
    [InlineData("{\"t\":\"k\",\"s\":30,\"e\":0,\"d\":true}", "e")]
    [InlineData("{\"t\":\"b\",\"b\":0,\"d\":[true]}", "d")]
    [InlineData("{\"t\":\"b\",\"b\":0,\"d\":null}", null)]
    public void BrokenFlag_names_the_first_flag_that_is_no_boolean(string data, string? broken)
    {
        var frame = new AgentFrame { Kind = "evt", Op = "screen.input", Data = JsonNode.Parse(data)!.AsObject() };
        Assert.Equal(broken, ScreenInput.BrokenFlag(frame));
    }
}
