using System.Diagnostics;

namespace Matgate.Agent;

// The agent is one file, and .NET unpacks its libraries into ~/.net/matgate-agent of whoever starts it (named after the file: a
// downloaded one has ~/.net/matgate-agent-osx-arm64). sudo on a Mac leaves HOME as it is: after "sudo matgate-agent setup" that
// folder - or the one of this version in it - is root's, and the agent does not start for the person any more ("Failure processing application bundle", exit 160): no icon, no window.
//
// So the service looks for such folders when it starts - every setup and every update starts it - and takes them out of the way;
// the person's next start unpacks anew, and the icon that could not start is started.
//
// The home folder is the person's, and a root that works in it by path could be led elsewhere by a link. So the script goes into
// a folder, looks where it really stands, and touches only what lies right there: whatever happens to the path meanwhile, it
// stays in that folder. ~/.net itself, where other programs keep their files too, is only given back to the person.
internal static class MacHomes
{
    private const string Script = """
        tray="$1"; plist="$2"
        enter() { cd -P "$1" 2>/dev/null && [ "$(/bin/pwd -P)" = "$1" ]; }
        roots() { [ -d "$1" ] && [ ! -L "$1" ] && [ "$(/usr/bin/stat -f %u "$1")" = 0 ]; }
        drop() { for folder in "$@"; do roots "$folder" && /bin/rm -rf "$folder" && found=1; done; }
        for home in /Users/*; do
          home="$(cd -P "$home" 2>/dev/null && /bin/pwd -P)" || continue
          owner="$(/usr/bin/stat -f %u "$home")" && [ "$owner" -ge 500 ] || continue
          enter "$home/.net" || continue
          found=
          roots . && /usr/sbin/chown "$owner" . && found=1
          drop ./matgate-agent*
          for unpacked in "$home"/.net/matgate-agent*; do
            enter "$unpacked" && drop ./*
          done
          cd /
          [ -n "$found" ] || continue
          echo "$home"
          [ -f "$plist" ] || continue
          /bin/launchctl kickstart "gui/$owner/$tray" >/dev/null 2>&1 || /bin/launchctl bootstrap "gui/$owner" "$plist" >/dev/null 2>&1
        done
        """;

    public static void FreeUnpackedFiles(Action<string> log)
    {
        if (!OperatingSystem.IsMacOS() || !UnixInstaller.IsRoot)
        {
            return;
        }

        try
        {
            var info = new ProcessStartInfo("/bin/sh", ["-c", Script.ReplaceLineEndings("\n"), "sh", UnixInstaller.TrayLabel, UnixInstaller.TrayAutostartPath]) { UseShellExecute = false, RedirectStandardOutput = true, WorkingDirectory = "/" };
            using var process = Process.Start(info)!;
            foreach (var home in process.StandardOutput.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                log($"The agent's unpacked files in {home} were root's (a setup with sudo): removed, so that it starts there again.");
            }

            process.WaitForExit();
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            log("The agent's unpacked files in the home folders were not looked at: " + exception.Message);
        }
    }
}
