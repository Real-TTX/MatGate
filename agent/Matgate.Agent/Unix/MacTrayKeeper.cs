using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Matgate.Agent.Unix.Screen;

namespace Matgate.Agent;

// The icon in the menu bar after an update. macOS remembers the signature of a program that starts at sign-in and refuses the first
// start of another file in its place (OS_REASON_CODESIGNING); the next start goes through. The icon that asked for the restart
// (UnixInstaller.RestartTrayJob) has ended by then, so nobody would ask again before the next sign-in. The service does: it runs
// already as the new version, whichever version the icon was.
internal static class MacTrayKeeper
{
    // An icon refused this often in a row is not left over from an update.
    internal const int MostTries = 5;

    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(15);

    public static async Task RunAsync(CancellationToken stopping)
    {
        var tries = 0;
        try
        {
            while (true)
            {
                await Task.Delay(Pause, stopping);
                if (Mac.ConsoleUser() is var user && user > 0 && File.Exists(UnixInstaller.TrayAutostartPath))
                {
                    tries = Look(user, tries);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The agent ends.
        }
    }

    // How often the icon has been started since it last ran.
    private static int Look(int user, int tries)
    {
        var job = string.Create(CultureInfo.InvariantCulture, $"gui/{user}/{UnixInstaller.TrayLabel}");
        if (Launchctl("print", job) is not { } said || !WasRefused(said))
        {
            return 0;
        }

        if (tries >= MostTries)
        {
            return tries;
        }

        AgentLog.Write("The icon in the menu bar: macOS refused its new version - starting it again");
        Launchctl("kickstart", job);
        return tries + 1;
    }

    // From what "launchctl print" says of the job: it does not run, and the signature was the reason. An icon somebody closed, or one
    // that ended by itself, has an exit code there and stays closed.
    internal static bool WasRefused(string said)
    {
        var lines = said.Split('\n', StringSplitOptions.TrimEntries);
        return !lines.Any(line => line.StartsWith("pid = ", StringComparison.Ordinal))
            && lines.Any(line => line.StartsWith("last exit reason = ", StringComparison.Ordinal) && line.Contains("OS_REASON_CODESIGNING", StringComparison.Ordinal));
    }

    // Null: launchctl refused (nobody's session, no such job) or did not answer.
    private static string? Launchctl(params string[] arguments)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("/bin/launchctl", arguments) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })!;
            var said = process.StandardOutput.ReadToEndAsync();
            process.ErrorDataReceived += (_, _) => { };
            process.BeginErrorReadLine();
            if (!process.WaitForExit(10000))
            {
                process.Kill();
                return null;
            }

            return process.ExitCode == 0 ? said.Result : null;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }
}
