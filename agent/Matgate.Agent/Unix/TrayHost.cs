using Tmds.DBus.Protocol;

namespace Matgate.Agent;

// What shows the icons of a Linux desktop - its panel, or GNOME's extension - can go and come back while the icon runs: a
// panel that starts anew, a GNOME that unlocks the screen. The new one knows no icon, and Avalonia (11) announces its own
// only to the first: it takes the empty owner of the name, which says that the old one went, for an owner. So this
// says when there is a new one, and the icon announces itself again.
internal static class TrayHost
{
    private const string Name = "org.kde.StatusNotifierWatcher";

    // For as long as the program runs. `cameBack` comes on the thread that called this (the UI thread).
    public static async void Watch(Action cameBack)
    {
        try
        {
            if (Address.Session is not { Length: > 0 } session)
            {
                return;
            }

            var bus = new Tmds.DBus.Protocol.Connection(session);
            await bus.ConnectAsync();
            var went = false;
            await bus.AddMatchAsync(
                new MatchRule { Type = MessageType.Signal, Sender = "org.freedesktop.DBus", Path = "/org/freedesktop/DBus", Interface = "org.freedesktop.DBus", Member = "NameOwnerChanged", Arg0 = Name },
                static (message, _) =>
                {
                    var reader = message.GetBodyReader();
                    reader.ReadString();
                    reader.ReadString();
                    return reader.ReadString();
                },
                (exception, owner, _, _) =>
                {
                    if (exception is not null)
                    {
                        return;
                    }

                    if (owner.Length == 0)
                    {
                        went = true;
                    }
                    else if (went)
                    {
                        // Only one that came back: the first one is Avalonia's own to find.
                        went = false;
                        cameBack();
                    }
                },
                ObserverFlags.None);
        }
        catch (Exception exception) when (exception is DBusException or ConnectException or IOException or InvalidOperationException)
        {
            // No bus: then nothing shows an icon either.
        }
    }
}
