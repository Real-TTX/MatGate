using System.Diagnostics;

namespace Matgate.Agent;

// The agent is one file, and .NET unpacks its libraries into ~/.net/matgate-agent of whoever starts it. sudo on a Mac leaves
// HOME as it is: after "sudo matgate-agent setup" that folder - or the one of this version in it - is root's, and the agent does
// not start for the person any more ("Failure processing application bundle", exit 160): no icon, no window.
//
// So the service looks for such folders when it starts - every setup and every update starts it - and takes them out of the way;
// the person's next start unpacks anew, and the icon that could not start is started. The home folder is the person's, and a root
// that works in it by path could be led elsewhere by a link. Therefore:
// - ~/.net, where other programs keep their files too, is given to the person as it is: the script stands in the folder, has
//   checked where it stands, and changes the owner of just that.
// - The agent's own folders are moved aside with the person's rights (they lie in the person's folder, so they may), and root
//   deletes only what then carries a name nobody knew before.
internal static class MacHomes
{
    private const string Script = """
        mark="$1"; tray="$2"; plist="$3"
        roots() { [ -d "$1" ] && [ ! -L "$1" ] && [ "$(/usr/bin/stat -f %u "$1")" = 0 ]; }
        for home in /Users/*; do
          home="$(cd -P "$home" 2>/dev/null && /bin/pwd -P)" || continue
          owner="$(/usr/bin/stat -f %u "$home")" && [ "$owner" -ge 500 ] || continue
          net="$home/.net"; found=
          if roots "$net"; then
            (cd -P "$net" && [ "$(/bin/pwd -P)" = "$net" ] && roots . && /usr/sbin/chown "$owner" .) && found=1
          fi
          for folder in "$net/matgate-agent" "$net/matgate-agent"/*; do
            roots "$folder" || continue
            /usr/bin/sudo -n -u "#$owner" /bin/mv "$folder" "$folder.$mark" && /bin/rm -rf "$folder.$mark" && found=1
          done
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
            var info = new ProcessStartInfo("/bin/sh", ["-c", Script.ReplaceLineEndings("\n"), "sh", "root-" + Guid.NewGuid().ToString("N"), UnixInstaller.TrayLabel, UnixInstaller.TrayAutostartPath]) { UseShellExecute = false, RedirectStandardOutput = true, WorkingDirectory = "/" };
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
