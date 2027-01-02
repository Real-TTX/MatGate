using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Matgate.Agent.Unix.Screen;

// The app the screen's helper runs as. From macOS 15 on the Mac asks the person at it whether a program may record the screen past the system's own picker, and remembers
// the answer - but only for a program in an app bundle: it looks the program up by the folder "*.app" it lies in (replayd: "Error resolving binary path and audit token"
// without one). A bare file is asked about at every start of a recording and twice at every change of its size.
//
// So whoever installs a bare program (the Matgate agent) puts a copy of it into an app and names it here; the helper is started from there. macOS keeps its permissions for the
// app apart from those of the bare program, so the person allows the app once more. Until then the helper runs as before: a Mac nobody sits at stays reachable.
//
// Permissions and questions go to the program that is responsible for a process - for what the service starts, that is the service. OwnItself makes the app its own.
internal static class MacScreenApp
{
    // The argument of a process that has been through OwnItself.
    public const string Own = "--own";

    private static string? _program;
    private static string _said = "";

    // The program in the app; null where there is none (a program that is an app itself, one that is not installed).
    public static string? Program
    {
        get => _program is { } program && File.Exists(program) ? program : null;
        set => _program = value;
    }

    // What the permissions are asked for.
    public static string Asking => Program ?? Environment.ProcessPath!;

    // The program to start the screen's helper from, in the session of `console` (0: in this one).
    public static string Choose(int console)
    {
        if (Program is not { } app)
        {
            return Environment.ProcessPath!;
        }

        var allowed = State(app, console);
        if (allowed is { Screen: true, Input: true })
        {
            return app;
        }

        var bare = State(Environment.ProcessPath!, console);
        var useApp = PrefersApp(allowed, bare);
        var say = useApp ? "" : "Screen: macOS has not allowed the app \"MatGate Agent\" yet (" + Text(allowed) + "); the screen is shown as before, and macOS asks about it each time.";
        if (say != _said && say.Length > 0)
        {
            AgentLog.Write(say);
        }

        _said = say;
        return useApp ? app : Environment.ProcessPath!;
    }

    // The app, unless it can do less than the bare program.
    internal static bool PrefersApp((bool Screen, bool Input)? app, (bool Screen, bool Input)? bare)
    {
        if (app is not { } there)
        {
            return false;
        }

        var before = bare ?? (false, false);
        return there.Screen == before.Screen ? there.Input || !before.Input : there.Screen;
    }

    private static string Text((bool Screen, bool Input)? state) =>
        state is { } now ? $"screen {(now.Screen ? "yes" : "no")}, accessibility {(now.Input ? "yes" : "no")}" : "it did not answer";

    private static (bool Screen, bool Input)? State(string program, int console)
    {
        try
        {
            var start = InSession(program, console);
            start.ArgumentList.Add("mac-permissions");
            start.ArgumentList.Add("--state");
            start.RedirectStandardOutput = true;
            using var process = Process.Start(start);
            if (process is null)
            {
                return null;
            }

            var said = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(5000))
            {
                process.Kill();
                return null;
            }

            return MacPermissions.Parse(said.Result);
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            return null;
        }
    }

    // A program started in the session of that user ("launchctl asuser"; 0: simply started).
    public static ProcessStartInfo InSession(string program, int console)
    {
        var start = new ProcessStartInfo(console > 0 ? "/bin/launchctl" : program) { UseShellExecute = false };
        if (console > 0)
        {
            start.ArgumentList.Add("asuser");
            start.ArgumentList.Add(console.ToString(CultureInfo.InvariantCulture));
            start.ArgumentList.Add(program);
        }

        return start;
    }

    // The program macOS gives the permissions to, for the probe.
    public static string Describe() => Environment.ProcessPath + (responsibility_get_pid_responsible_for_pid(Environment.ProcessId) == Environment.ProcessId ? "" : ", started by another program that macOS asks for");

    // In the app, started by another program: this process starts itself anew in its place (the number stays), responsible for itself from then on. Returns only when there is
    // nothing to do, or when macOS did not do it - then it goes on as what it is.
    public static unsafe void OwnItself(string[] args)
    {
        if (Environment.ProcessPath is not { } program || program != Program || args.Contains(Own))
        {
            return;
        }

        nint attributes = 0;
        var texts = new List<nint>();
        try
        {
            if (responsibility_get_pid_responsible_for_pid(Environment.ProcessId) == Environment.ProcessId || posix_spawnattr_init(ref attributes) != 0)
            {
                return;
            }

            string[] all = [program, .. args, Own];
            var list = stackalloc nint[all.Length + 1];
            for (var index = 0; index < all.Length; index++)
            {
                texts.Add(list[index] = Marshal.StringToCoTaskMemUTF8(all[index]));
            }

            list[all.Length] = 0;
            // In place of this process (POSIX_SPAWN_SETEXEC).
            if (posix_spawnattr_setflags(ref attributes, 0x0040) == 0 && responsibility_spawnattrs_setdisclaim(ref attributes, 1) == 0)
            {
                posix_spawn(0, texts[0], 0, ref attributes, list, *_NSGetEnviron());
            }
        }
        catch (EntryPointNotFoundException)
        {
            // Not Apple's public functions, though there since macOS 10.14.
        }
        finally
        {
            texts.ForEach(Marshal.FreeCoTaskMem);
            if (attributes != 0)
            {
                _ = posix_spawnattr_destroy(ref attributes);
            }
        }
    }

    [DllImport(Mac.LibSystem)]
    private static extern int responsibility_get_pid_responsible_for_pid(int pid);

    [DllImport(Mac.LibSystem)]
    private static extern int responsibility_spawnattrs_setdisclaim(ref nint attributes, int disclaim);

    [DllImport(Mac.LibSystem)]
    private static extern int posix_spawnattr_init(ref nint attributes);

    [DllImport(Mac.LibSystem)]
    private static extern int posix_spawnattr_setflags(ref nint attributes, short flags);

    [DllImport(Mac.LibSystem)]
    private static extern int posix_spawnattr_destroy(ref nint attributes);

    [DllImport(Mac.LibSystem)]
    private static extern unsafe int posix_spawn(nint pid, nint path, nint actions, ref nint attributes, nint* arguments, nint* environment);

    [DllImport(Mac.LibSystem)]
    private static extern unsafe nint** _NSGetEnviron();
}
