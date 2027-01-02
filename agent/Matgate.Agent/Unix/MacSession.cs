using System.Diagnostics;
using System.Security;

namespace Matgate.Agent;

// What the setup window does on a Mac once the agent is installed, as the person at it and in their session - the elevated
// half of the setup is root and belongs to no session:
//
//   the icon in the menu bar comes up now, not only at the next sign-in
//   the installed agent asks for the two permissions the screen needs and says which of them it has
//
// Both are jobs of launchd in this session. That matters for the permissions: macOS gives them to the program that is
// responsible for a process, and for whatever this window starts itself that would be the setup app, not the agent.
internal sealed class MacSession : IDisposable
{
    private const string PermissionsLabel = UnixInstaller.LaunchLabel + ".permissions";

    private readonly string _folder = Directory.CreateTempSubdirectory("matgate-agent-").FullName;

    private string Said => Path.Combine(_folder, "permissions.txt");

    private static string Session => "gui/" + UnixInstaller.UserId;

    // person: whose session, when root starts it (a setup with sudo); without one the own.
    public static void StartTray(string? person = null)
    {
        if (File.Exists(UnixInstaller.TrayAutostartPath))
        {
            // Refused when this session knows the job already: one that runs (an update, changed settings) restarts itself from the
            // new program and is left alone by kickstart; one that ended with an agent removed since the sign-in is started by it.
            var session = person is null ? Session : "gui/" + person;
            if (!Launchctl("bootstrap", session, UnixInstaller.TrayAutostartPath))
            {
                Launchctl("kickstart", session + "/" + UnixInstaller.TrayLabel);
            }
        }
    }

    // Starts the installed agent (its app, which the permissions are for) as "mac-permissions --watch" (Mat.Agent's MacPermissions); it ends by itself.
    public bool WatchPermissions()
    {
        var job = Path.Combine(_folder, PermissionsLabel + ".plist");
        File.WriteAllText(job, $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
                <key>Label</key><string>{PermissionsLabel}</string>
                <key>ProgramArguments</key>
                <array>
                    <string>{(File.Exists(MacApp.Program) ? MacApp.Program : UnixInstaller.InstalledProgram)}</string>
                    <string>mac-permissions</string>
                    <string>--watch</string>
                </array>
                <key>RunAtLoad</key><true/>
                <key>ProcessType</key><string>Interactive</string>
                <key>StandardOutPath</key><string>{SecurityElement.Escape(Said)}</string>
            </dict>
            </plist>

            """);
        // Left from a window that was ended the hard way.
        Launchctl("bootout", Session + "/" + PermissionsLabel);
        return Launchctl("bootstrap", Session, job);
    }

    // The last thing the agent said about its permissions; null as long as it said nothing.
    public (bool Screen, bool Input)? Permissions()
    {
        try
        {
            using var file = new FileStream(Said, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(file);
            return Matgate.Agent.Unix.Screen.MacPermissions.Parse(reader.ReadToEnd());
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static int Try()
    {
        StartTray();
        using var session = new MacSession();
        var started = session.WatchPermissions();
        for (var i = 0; started && i < 30 && session.Permissions() is null; i++)
        {
            Thread.Sleep(500);
        }

        Console.WriteLine("permissions job: " + (started ? "started" : "refused") + ", said: " + (session.Permissions()?.ToString() ?? "nothing"));
        return session.Permissions() is null ? 1 : 0;
    }

    public void Dispose()
    {
        Launchctl("bootout", Session + "/" + PermissionsLabel);
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static bool Launchctl(params string[] arguments)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("/bin/launchctl", arguments) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true })!;
            process.OutputDataReceived += (_, _) => { };
            process.ErrorDataReceived += (_, _) => { };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            return process.WaitForExit(10000) && process.ExitCode == 0;
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }
}
