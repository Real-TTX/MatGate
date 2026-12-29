namespace Matgate.Agent;

// One icon per person and screen. MatSingleInstance alone does not see to that here: .NET keeps a named mutex per session of the kernel
// (setsid), and a desktop starts its autostart entries, its menu entries and what somebody types in a terminal in different
// ones. So the icon also holds a lock on a file in the person's own folder; the system lets go of it when the process ends,
// however it ends.
internal static class TrayPlace
{
    // False: another icon of this person runs. `place` is what holds the lock; null where no lock can be had, and then the
    // icon runs without one.
    public static bool Take(string folder, string? screen, out FileStream? place)
    {
        place = null;
        var file = Path.Combine(folder, $"matgate-agent-tray{screen?.Replace('/', '_')}.lock");
        try
        {
            place = new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return true;
        }
        catch (IOException)
        {
            return !File.Exists(file);
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
    }

    // Linux: somebody can be signed in at two desktops at once (at the machine and over xrdp), and each has its icon and its
    // windows. ":0.0" is ":0". Null: one icon, as on a Mac.
    public static string? Screen(string? display) =>
        !OperatingSystem.IsLinux() || string.IsNullOrEmpty(display) ? null
        : display.LastIndexOf('.') is var dot && dot > display.LastIndexOf(':') ? display[..dot] : display;

    // The folder of the session (Linux: /run/user/<id>), else one in the home folder: both are this person's alone.
    public static string Folder()
    {
        if (Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } session && Directory.Exists(session))
        {
            return session;
        }

        if (OperatingSystem.IsMacOS())
        {
            return Path.GetTempPath();
        }

        var own = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache", "matgate-agent");
        try
        {
            Directory.CreateDirectory(own);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // No home folder to write to: Take then goes without a lock.
        }

        return own;
    }
}
