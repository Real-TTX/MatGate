using System.Text.Json.Nodes;

namespace Mat.Remote.Contracts.Desk;

// What "view" means for a screen session (docs/thixdesk-plan.md, step 10): picture and sound reach the viewer, and nothing the viewer sends reaches the machine - no mouse, no keys,
// no Ctrl+Alt+Del, no clipboard, no files, no window brought to the front, no controller or microphone, and no change of the machine's resolution. One list for every place that holds
// a session to it: the desk host (DeskGate) and the agent's screen of an installed device (ScreenPlugin). The server's relay (DeskRelay) drops the same input through ScreenOps and takes the
// resolution out with Tame. A text for the person at a phone (desk.text, step 17 C) is no input: it is shown there and touches nothing of the machine, so it is not in this list - the relay passes
// it on its own way (DeskTextPass), and only to a host that says it takes texts, which no PC does.
public static class ViewOnly
{
    // server -> agent of an installed device: { session, viewOnly } - the mode changed (the viewer was given control, or lost it again). A desk host (DeskHandshake) knows its mode itself.
    public const string ModeEvent = "screen.mode";

    // What a watching viewer may still send: the acknowledgement of a picture, the wish for a key picture, quality and size of the picture (not the machine's resolution: see Tame), the sound
    // and the list of windows. Everything else is dropped.
    private static readonly HashSet<string> Allowed =
    [
        "screen.ack", "screen.key", "screen.config", "screen.audio", "screen.windows", "screen.close",
        // Step 15: the host's own switch of the picture to PyroWave and back (DeskLanOps.Use) - a watching viewer gets the fast picture as well.
        DeskLanOps.Use,
        // Step 15: asking for the direct connection and stopping it touch nothing of the machine.
        DeskLanOps.Request, DeskLanOps.Stop,
    ];

    public static bool Allows(string op) => Allowed.Contains(op);

    // The fields of a screen.config that change the machine itself (its display mode): taken out of what a watching viewer sends.
    public static void Tame(JsonObject data)
    {
        data.Remove("resolution");
        data.Remove("fitWidth");
        data.Remove("fitHeight");
    }

    // For screen.open of a watched session: the machine's resolution stays as it is.
    public static void TameOpen(JsonObject data)
    {
        data["resolution"] = "native";
        data["fitWidth"] = 0;
        data["fitHeight"] = 0;
    }
}
