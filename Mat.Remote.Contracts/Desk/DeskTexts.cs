using System.Text;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Mat.Remote.Contracts.Desk;

// Step 17 C (docs/thixdesk-plan.md): text between the supporter and the person at a host that can only be watched (QuickDesk for iOS). A message of its own, NOT a clipboard: the other side
// shows it, and it reaches a clipboard only when the person there taps "copy". So it changes nothing of the machine and may pass in "view" - ViewOnly and ScreenOps stay as they are, and a PC,
// which does not say DeskApi.HostFeatureText, never gets one.

// desk.text, either way. Id: the sender's own (DeskTexts.IsId); a text sent again (no answer came) keeps its id, and the receiver shows it once.
public sealed record DeskText(string Session, string Id, string Text);

// desk.textState, the answer to a desk.text: "received" (the receiver has it on its screen) or "refused" with a reason (the server says it, or the receiver).
public sealed record DeskTextState(string Session, string Id, string State, string? Reason = null);

public static class DeskTextStates
{
    public const string Received = "received";
    public const string Refused = "refused";
}

// "unsupported" (the server, the host or the viewer does not know texts, or the viewer has no account), "not_accepted" (the session was not let in yet), "empty", "too_long"
// (DeskTexts.MaxLength), "too_many" (DeskTexts.PerMinute).
public static class DeskTextRefusals
{
    public const string Unsupported = "unsupported";
    public const string NotAccepted = "not_accepted";
    public const string Empty = "empty";
    public const string TooLong = "too_long";
    public const string TooMany = "too_many";
}

public static class DeskTexts
{
    // The longest text, in UTF-16 units (as C#, JavaScript and Swift's utf16 count them): an address, a key, a page of an error message.
    public const int MaxLength = 10_000;

    // How many texts one side may send in a minute.
    public const int PerMinute = 20;

    // How long the sender waits for desk.textState before it says that the text did not arrive.
    public static readonly TimeSpan AnswerTime = TimeSpan.FromSeconds(10);

    public const int MaxIdLength = 64;

    public static bool IsId(string? id) => id is { Length: > 0 and <= MaxIdLength } && id.All(character => char.IsAsciiLetterOrDigit(character) || character == '-');

    // The text as it is shown and copied: line ends are "\n"; control characters (but the tab), halves of a surrogate pair and the invisible marks that turn the direction of writing are left
    // out - what a person reads is what they copy. Both the server and the receiver do it.
    public static string Clean(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }

        var clean = new StringBuilder(text.Length);
        for (var index = 0; index < text.Length; index++)
        {
            var character = text[index];
            if (character == '\r')
            {
                clean.Append('\n');
                if (index + 1 < text.Length && text[index + 1] == '\n')
                {
                    index++;
                }
            }
            else if (character is '\n' or '\t')
            {
                clean.Append(character);
            }
            else if (char.IsHighSurrogate(character))
            {
                if (index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
                {
                    clean.Append(character).Append(text[++index]);
                }
            }
            else if (!char.IsLowSurrogate(character) && !char.IsControl(character) && character is not (>= '\u202A' and <= '\u202E') and not (>= '\u2066' and <= '\u2069'))
            {
                clean.Append(character);
            }
        }

        return clean.ToString();
    }

    // Whether there is anything to read in it.
    public static bool IsEmpty(string text) => string.IsNullOrWhiteSpace(text);

    // Why a cleaned text is not sent on; null when it may go.
    public static string? Refusal(string clean) => IsEmpty(clean) ? DeskTextRefusals.Empty : clean.Length > MaxLength ? DeskTextRefusals.TooLong : null;

    // A string of a frame; null when it is none (a JSON string can name half a surrogate pair, which .NET refuses to read).
    public static string? Read(JsonObject? data, string name)
    {
        try
        {
            return data?[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    // Whether a viewer's desk.hello (or the server's to the host) says that the viewer takes texts.
    public static bool IsOffered(JsonObject? data) => data?["text"] is JsonValue value && value.TryGetValue<bool>(out var offered) && offered;
}
