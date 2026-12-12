using System.Text.Json.Nodes;

namespace Matgate.Agent.Screen;

// What a viewer's screen.input must look like before it reaches the mouse and the keyboard.
public static class ScreenInput
{
    // d: down (key, button), e: the extended half of the keyboard.
    private static readonly string[] Flags = ["d", "e"];

    // The input's flags: when present, a JSON true or false and nothing else (absent or null reads as false). The name of the first that is not - a number,
    // a text, an object (the input is broken and dropped); null when all are fine.
    public static string? BrokenFlag(AgentFrame frame)
    {
        foreach (var name in Flags)
        {
            if (frame.Data?[name] is { } node && (node is not JsonValue value || !value.TryGetValue<bool>(out _)))
            {
                return name;
            }
        }

        return null;
    }
}
