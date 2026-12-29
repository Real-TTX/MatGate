using System.Diagnostics;
using Matgate.Agent.Setup;

namespace Matgate.Agent;

// What a Linux desktop has of the agent besides the icon's autostart entry (UnixInstaller.TrayAutostartPath):
//
//   the entry in the menu of the applications: opens Info - the only way there on a desktop that shows no icons (GNOME
//   without an extension) - and offers the restart of the service in its context menu
//   the icon right after the setup, not only at the next sign-in
//
// and how a signed-in person starts, stops and restarts the service: they ask systemd themselves, and the machine's own
// rules (polkit) decide, as for every other service. Nothing here gives anybody a right they do not have.
internal static class LinuxDesktop
{
    // /usr/local: what an administrator puts on a machine, and every desktop looks there.
    public const string MenuEntryPath = "/usr/local/share/applications/matgate-agent.desktop";

    public static string IconPath => Path.Combine(UnixInstaller.ProgramFolder, "matgate-agent.png");

    // ---- files -----------------------------------------------------------------------------------------------

    internal static string MenuEntry() => $"""
        [Desktop Entry]
        Type=Application
        Name=MatGate Agent
        GenericName=Remote access agent
        GenericName[de]=Agent für den Fernzugriff
        Comment=State, connection details and restart
        Comment[de]=Status, Verbindungsdaten und Neustart
        Exec={UnixInstaller.InstalledProgram} tray --info
        TryExec={UnixInstaller.InstalledProgram}
        Icon={IconPath}
        Terminal=false
        Categories=Network;RemoteAccess;
        Keywords=MatGate;Fernwartung;Remote;
        StartupWMClass=matgate-agent
        Actions=restart;

        [Desktop Action restart]
        Name=Restart service …
        Name[de]=Dienst neu starten …
        Exec={UnixInstaller.InstalledProgram} tray --restart

        """.ReplaceLineEndings("\n");

    internal static string AutostartEntry() => $"""
        [Desktop Entry]
        Type=Application
        Name=MatGate Agent
        Comment=The MatGate agent's icon in the notification area
        Exec={UnixInstaller.InstalledProgram} tray
        TryExec={UnixInstaller.InstalledProgram}
        Icon={IconPath}
        Terminal=false
        NoDisplay=true
        X-GNOME-Autostart-enabled=true

        """.ReplaceLineEndings("\n");

    // The menu entry and its icon, written where they are missing or old: by the setup, and by the service when it starts -
    // an agent that MatGate updated had no setup. A machine without a desktop has two small files nobody looks at.
    public static void WriteMenuEntry()
    {
        try
        {
            using (var picture = typeof(LinuxDesktop).Assembly.GetManifestResourceStream("matgate-agent.png"))
            {
                if (picture is not null && (!File.Exists(IconPath) || new FileInfo(IconPath).Length != picture.Length))
                {
                    using var file = File.Create(IconPath);
                    picture.CopyTo(file);
                }
            }

            MakeReadable(IconPath);
            WriteReadable(MenuEntryPath, MenuEntry());
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A system that is read-only there goes without the entry; the icon is not touched by it.
        }
    }

    // For everybody to read, whatever umask the administrator's shell has: the desktop of a person reads it, not root.
    internal static void WriteReadable(string path, string text)
    {
        if (!Directory.Exists(Path.GetDirectoryName(path)))
        {
            MakeFolder(Path.GetDirectoryName(path)!);
        }

        if (!File.Exists(path) || File.ReadAllText(path) != text)
        {
            File.WriteAllText(path, text);
        }

        MakeReadable(path);
    }

    // Everybody starts the icon and the setup from the program's folder, too.
    internal static void MakeFolder(string path)
    {
        Directory.CreateDirectory(path);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
    }

    private static void MakeReadable(string path) =>
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);

    // ---- the icon, now ---------------------------------------------------------------------------------------

    // The setup runs as root and belongs to no desktop. Everybody signed in at one has a service manager of their own that knows
    // it (DISPLAY); that one starts the icon, as this person and in their session. An icon that runs already starts again by
    // itself (AgentTray.StartsAgain). Where this does not work, the icon comes at the next sign-in.
    public static void StartTrays()
    {
        foreach (var user in People(Output("loginctl", "list-sessions", "--no-legend", "--no-pager"), session => Output("loginctl", "show-session", session, "--property=Class", "--value")))
        {
            var runtime = "/run/user/" + user;
            if (TrayRuns(user) || !File.Exists(runtime + "/bus") || Output("id", "-nu", user.ToString(System.Globalization.CultureInfo.InvariantCulture)).Trim() is not { Length: > 0 } name)
            {
                continue;
            }

            string[] asPerson = ["as-user", name, "--", "/usr/bin/env", "XDG_RUNTIME_DIR=" + runtime, "DBUS_SESSION_BUS_ADDRESS=unix:path=" + runtime + "/bus"];
            if (HasDisplay(Output(UnixInstaller.InstalledProgram, [.. asPerson, "systemctl", "--user", "show-environment"])))
            {
                // KillMode=process: after an update the icon starts its successor and ends, and that one must stay.
                Output(UnixInstaller.InstalledProgram, [.. asPerson, "systemd-run", "--user", "--collect", "--quiet", "--property=KillMode=process", UnixInstaller.InstalledProgram, "tray", "--ensure"]);
            }
        }
    }

    // The same from the setup's window, which runs as the person and knows the desktop itself.
    public static void StartTray()
    {
        if (!File.Exists(UnixInstaller.TrayAutostartPath))
        {
            return;
        }

        try
        {
            // A session of its own: it outlives the terminal the setup may have been started in.
            Process.Start(new ProcessStartInfo("setsid", ["-f", UnixInstaller.InstalledProgram, "tray", "--ensure"]) { UseShellExecute = false })?.Dispose();
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // It comes at the next sign-in.
        }
    }

    // The people of `loginctl list-sessions` (session, user id, name, ...): not the sign-in screen, which is a session too.
    internal static IReadOnlyList<uint> People(string sessions, Func<string, string> classOf) =>
        sessions.Split('\n')
            .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Where(columns => columns.Length >= 2 && uint.TryParse(columns[1], out var user) && user != 0 && classOf(columns[0]).Trim() == "user")
            .Select(columns => uint.Parse(columns[1], System.Globalization.CultureInfo.InvariantCulture))
            .Distinct()
            .ToList();

    internal static bool HasDisplay(string environment) =>
        environment.Split('\n').Any(line => line.StartsWith("DISPLAY=", StringComparison.Ordinal) && line.Trim().Length > "DISPLAY=".Length);

    private static bool TrayRuns(uint user)
    {
        foreach (var folder in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(folder), out var pid))
            {
                continue;
            }

            try
            {
                var arguments = File.ReadAllText(Path.Combine(folder, "cmdline")).Split('\0');
                if (arguments.Length > 1 && arguments[0] == UnixInstaller.InstalledProgram && arguments[1] == "tray" && Unix.Screen.XServers.Owner(pid) == user)
                {
                    return true;
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Gone meanwhile.
            }
        }

        return false;
    }

    // ---- the service -----------------------------------------------------------------------------------------

    // systemd's word for the service (active, activating, inactive, failed ...), for everybody to ask. "" without systemd.
    internal static string ServiceState() => Output("systemctl", "show", UnixInstaller.ServiceName + ".service", "--property=ActiveState", "--value").Trim();

    // start, stop or restart, asked by whoever is signed in: systemd has polkit decide, and polkit asks for a password in a
    // window of the desktop - or says no.
    public static Asked Control(string command)
    {
        var asked = Stopwatch.StartNew();
        var (code, said) = Execute("systemctl", [command, UnixInstaller.ServiceName + ".service"]);
        return code == 0 ? Asked.Done : Refusal(said, asked.Elapsed);
    }

    // Somebody was asked and closed the question: they know. A "no" that comes at once asked nobody (a rule of the machine), and
    // like everything else (no window to ask in, no systemd, a service that does not start) it is said to them.
    internal static Asked Refusal(string said, TimeSpan after) =>
        said.Contains("denied", StringComparison.OrdinalIgnoreCase) && after > TimeSpan.FromSeconds(1.5) ? Asked.Declined : Asked.NotPossible;

    // Root asks here, partly through the bus of a person: whatever answers there must not hold the setup.
    private static string Output(string program, params string[] arguments) => Execute(program, arguments, TimeSpan.FromSeconds(10)) is (0, var said) ? said : "";

    private static (int Code, string Said) Execute(string program, IReadOnlyList<string> arguments, TimeSpan? atMost = null)
    {
        try
        {
            var info = new ProcessStartInfo(program, arguments) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            info.Environment["LC_ALL"] = "C";
            using var process = Process.Start(info)!;
            var error = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(atMost ?? Timeout.InfiniteTimeSpan))
            {
                process.Kill(entireProcessTree: true);
                return (-1, "");
            }

            var said = process.ExitCode == 0 ? output : error;
            return (process.ExitCode, said.Wait(TimeSpan.FromSeconds(2)) ? said.Result : "");
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return (-1, exception.Message);
        }
    }
}
