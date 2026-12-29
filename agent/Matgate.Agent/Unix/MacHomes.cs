using System.Diagnostics;

namespace Matgate.Agent;

// The agent is one file, and .NET unpacks its libraries into ~/.net/matgate-agent of whoever starts it. sudo on a Mac leaves
// HOME as it is: after "sudo matgate-agent setup" that folder - or the one of this version in it - is root's, and the agent does
// not start for the person any more ("Failure processing application bundle", exit 160): no icon, no window.
//
// So the service looks for such folders when it starts - every setup and every update starts it - and takes them out of the way;
// the person's next start unpacks anew. The home folder is the person's, and a root that works in it by path could be led
// elsewhere: moved is with the person's own rights (their folder, so they may), and root deletes only what then carries a name
// nobody knew before.
internal static class MacHomes
{
    private const string Script = """
        mark="$1"
        for home in /Users/*; do
          owner="$(/usr/bin/stat -f %u "$home")" && [ "$owner" -ge 500 ] || continue
          [ -n "$(/usr/bin/find "$home/.net" "$home/.net/matgate-agent" -maxdepth 1 -type d -uid 0 \( -name .net -o -path '*/.net/matgate-agent*' \) 2>/dev/null)" ] || continue
          /usr/bin/sudo -n -u "#$owner" /bin/sh -c '
            cd "$1" || exit
            for folder in .net .net/matgate-agent .net/matgate-agent/*; do
              [ -d "$folder" ] && [ ! -L "$folder" ] && [ "$(/usr/bin/stat -f %u "$folder")" = 0 ] && /bin/mv "$folder" "$folder.$2"
            done' sh "$home" "$mark"
          /bin/rm -rf "$home/.net.$mark/matgate-agent" "$home/.net/matgate-agent.$mark" "$home"/.net/matgate-agent/*".$mark"
          /bin/rmdir "$home/.net.$mark" 2>/dev/null
          echo "$home"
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
            var info = new ProcessStartInfo("/bin/sh", ["-c", Script.ReplaceLineEndings("\n"), "sh", "root-" + Guid.NewGuid().ToString("N")]) { UseShellExecute = false, RedirectStandardOutput = true, WorkingDirectory = "/" };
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
