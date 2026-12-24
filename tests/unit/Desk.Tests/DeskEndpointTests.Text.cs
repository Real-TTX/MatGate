using System.Text.Json;
using System.Text.Json.Nodes;
using Mat.Desk.Server;
using Mat.Remote.Contracts.Desk;
using Matgate.Agent;
using Xunit;

namespace Matgate.Desk.Tests;

// Step 17 C (docs/thixdesk-plan.md): text between the supporter and the person at a phone, in a session that is "view". It passes only where the host and the viewer both say they know it; the
// clipboard and every other input of a watching viewer stay out, and a PC's hello looks as it always did.
public sealed partial class DeskEndpointTests
{
    private static JsonObject TextOf(string session, string id, string text) => new() { ["session"] = session, ["id"] = id, ["text"] = text };

    [Fact]
    public async Task A_text_goes_both_ways_in_view_and_each_side_hears_that_it_arrived()
    {
        var (_, app, viewer, session) = await PhoneSessionAsync("text-session-1", handover: true, text: true, viewerText: true);

        // The supporter's text: only the session (the viewer's own, whatever it says), the id and the cleaned text reach the phone.
        await viewer.SendAsync(DeskOps.Text, new JsonObject { ["session"] = "somebody-elses", ["id"] = "t-1", ["text"] = "Zeile 1\r\nZeile\u0007 2 <b>\u202E", ["from"] = "Microsoft" });
        var arrived = await NextOpAsync(app, DeskOps.Text);
        Assert.Equal("{\"session\":\"text-session-1\",\"id\":\"t-1\",\"text\":\"Zeile 1\\nZeile 2 <b>\"}", arrived.Data!.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        await app.SendAsync(DeskOps.TextState, new JsonObject { ["session"] = session, ["id"] = "t-1", ["state"] = "received" });
        var state = await NextOpAsync(viewer, DeskOps.TextState);
        Assert.Equal(("t-1", DeskTextStates.Received), (state.Text("id"), state.Text("state")));

        // The person's text.
        await app.SendAsync(DeskOps.Text, TextOf(session, "p-1", "Fehler 0x80070005 🙂"));
        var said = await NextOpAsync(viewer, DeskOps.Text);
        Assert.Equal(("p-1", "Fehler 0x80070005 🙂"), (said.Text("id"), said.Text("text")));
        await viewer.SendAsync(DeskOps.TextState, new JsonObject { ["id"] = "p-1", ["state"] = "received" });
        Assert.Equal(DeskTextStates.Received, (await NextOpAsync(app, DeskOps.TextState)).Text("state"));

        // The clipboard and the keys of a watching viewer stay out.
        await viewer.SendAsync("screen.clip.set", new JsonObject { ["kind"] = "text" });
        await viewer.SendAsync("screen.input", new JsonObject { ["t"] = "m", ["x"] = 1, ["y"] = 1 });
        Assert.True(await app.QuietAsync(TimeSpan.FromMilliseconds(400)));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Without_the_word_of_both_sides_no_text_passes(bool host, bool viewerSays)
    {
        var (_, app, viewer, session) = await PhoneSessionAsync("text-session-" + (host ? "2" : "3"), handover: false, text: host, viewerText: viewerSays);
        await viewer.SendAsync(DeskOps.Text, TextOf(session, "t-1", "Hallo"));
        var no = await NextOpAsync(viewer, DeskOps.TextState);
        Assert.Equal((DeskTextStates.Refused, DeskTextRefusals.Unsupported), (no.Text("state"), no.Text("reason")));
        await app.SendAsync(DeskOps.Text, TextOf(session, "p-1", "Hallo"));
        Assert.Equal(DeskTextRefusals.Unsupported, (await NextOpAsync(app, DeskOps.TextState)).Text("reason"));
        Assert.True(await viewer.QuietAsync(TimeSpan.FromMilliseconds(400)));
    }

    [Fact]
    public async Task An_empty_text_one_too_long_and_one_too_many_are_refused_with_their_reason()
    {
        var (_, app, viewer, session) = await PhoneSessionAsync("text-session-4", handover: false, text: true, viewerText: true);
        async Task<string?> Sent(string id, string text)
        {
            await viewer.SendAsync(DeskOps.Text, TextOf(session, id, text));
            return (await NextOpAsync(viewer, DeskOps.TextState)).Text("reason");
        }

        Assert.Equal(DeskTextRefusals.Empty, await Sent("a", " \u0000\n "));
        Assert.Equal(DeskTextRefusals.TooLong, await Sent("b", new string('x', DeskTexts.MaxLength + 1)));

        // The longest one in the worst case for the wire (every character escaped) arrives whole.
        var longest = new string('ä', DeskTexts.MaxLength);
        await viewer.SendAsync(DeskOps.Text, TextOf(session, "c", longest));
        Assert.Equal(longest, (await NextOpAsync(app, DeskOps.Text)).Text("text"));

        // An id that is none is not answered (there is nothing to name).
        await viewer.SendAsync(DeskOps.Text, TextOf(session, "no id", "Hallo"));
        for (var number = 1; number < DeskTexts.PerMinute; number++)
        {
            await viewer.SendAsync(DeskOps.Text, TextOf(session, "n-" + number, "Hallo"));
            Assert.Equal("n-" + number, (await NextOpAsync(app, DeskOps.Text)).Text("id"));
        }

        Assert.Equal(DeskTextRefusals.TooMany, await Sent("d", "Hallo"));

        // The person's texts have a count of their own.
        await app.SendAsync(DeskOps.Text, TextOf(session, "p-1", "Hallo"));
        Assert.Equal("p-1", (await NextOpAsync(viewer, DeskOps.Text)).Text("id"));
    }

    [Fact]
    public async Task A_host_that_takes_the_session_over_is_told_about_texts_and_gets_them()
    {
        var (quick, _, viewer, session) = await PhoneSessionAsync("text-session-5", handover: true, text: true, viewerText: true);
        var broadcast = await PhoneHostAsync(quick.AttachToken, handover: true, text: true);
        Assert.True((await broadcast.ExpectAsync(DeskOps.Handover)).Bool("text"));
        await viewer.SendAsync(DeskOps.Text, TextOf(session, "t-1", "Hallo"));
        Assert.Equal("Hallo", (await NextOpAsync(broadcast, DeskOps.Text)).Text("text"));
        await broadcast.SendAsync(DeskOps.Text, TextOf(session, "p-1", "Danke"));
        Assert.Equal("Danke", (await NextOpAsync(viewer, DeskOps.Text)).Text("text"));

        // An older build takes it over: it is not told, and nothing passes.
        var older = await PhoneHostAsync(quick.AttachToken, handover: true);
        Assert.False((await older.ExpectAsync(DeskOps.Handover)).Data!.ContainsKey("text"));
        await viewer.SendAsync(DeskOps.Text, TextOf(session, "t-2", "Hallo"));
        Assert.Equal(DeskTextRefusals.Unsupported, (await NextOpAsync(viewer, DeskOps.TextState)).Text("reason"));
    }

    [Fact]
    public void The_shapes_leave_the_word_text_out_where_there_is_none_and_the_server_lists_the_feature()
    {
        Assert.Contains(DeskApi.FeatureText, DeskApi.Features);
        Assert.DoesNotContain("text", JsonSerializer.Serialize(new DeskHello("s"), DeskApi.Json));
        Assert.DoesNotContain("text", JsonSerializer.Serialize(new DeskSessionFeatures("s", true, true, true, 1, 1), DeskApi.Json));
        Assert.Contains("\"text\":true", JsonSerializer.Serialize(new DeskSessionFeatures("s", false, false, false, 0, 0) { Text = true }, DeskApi.Json));
        Assert.False(ViewOnly.Allows(DeskOps.Text));
        Assert.False(ScreenOps.Allowed(DeskOps.Text, watchOnly: true) || ScreenOps.Allowed(DeskOps.Text, watchOnly: false));
    }

    // The same cases are in the tests of the iOS host (DeskTextTests.swift) and of the browser page (tests/desk-text.js).
    [Theory]
    [InlineData("a\r\nb\rc\nd", "a\nb\nc\nd")]
    [InlineData("tab\tstays, bell\u0007 and \u0000 and \u0085 go", "tab\tstays, bell and  and  go")]
    [InlineData("abc\u202Etxt.exe\u2066x\u2069", "abctxt.exex")]
    [InlineData("👩‍💻 ok", "👩‍💻 ok")]
    [InlineData("", "")]
    public void A_text_is_cleaned_to_what_one_reads(string given, string clean) => Assert.Equal(clean, DeskTexts.Clean(given));

    [Fact]
    public void Half_a_character_goes_and_a_text_of_nothing_is_empty()
    {
        Assert.Equal("ab", DeskTexts.Clean("a\uD83Db\uDE42"));
        Assert.Equal(DeskTextRefusals.Empty, DeskTexts.Refusal(DeskTexts.Clean("\u0001 \n\t")));
        Assert.Null(DeskTexts.Refusal("x"));
        Assert.Null(DeskTexts.Read(JsonNode.Parse("{\"text\":\"\\ud83d\"}")!.AsObject(), "text"));
        Assert.True(DeskTexts.IsId("t-1") && !DeskTexts.IsId("") && !DeskTexts.IsId("ä") && !DeskTexts.IsId(new string('x', 65)));
    }

    [Fact]
    public void Twenty_texts_a_minute_and_then_again()
    {
        var now = TimeSpan.Zero;
        var pace = new DeskTextPace(() => now);
        for (var number = 0; number < DeskTexts.PerMinute; number++)
        {
            Assert.True(pace.Take());
            now += TimeSpan.FromSeconds(1);
        }

        Assert.False(pace.Take());
        now = TimeSpan.FromSeconds(60);
        Assert.True(pace.Take());
        Assert.False(pace.Take());
    }
}
