using System.Runtime.InteropServices;

namespace Matgate.Agent;

// macOS runs what the setup window asks an administrator for through AppleScript ("do shell script ... with administrator
// privileges"), and a program started that way does not hear when its own child processes end: the signal for it (SIGCHLD)
// comes blocked or ignored, and both are inherited. .NET waits for exactly that signal - every tool the setup called
// (security, codesign, launchctl) then seemed to run forever and was given up after 30 seconds: the installation took minutes,
// and the agent's own signature failed, which is what keeps macOS' permissions over an update.
//
// Called first thing in the program, before anything starts a process or uses the console (that is when .NET sets up its signals).
public static class MacSignals
{
    private const int SigChld = 20;
    private const int Unblock = 2;

    public static void HearChildren()
    {
        if (!OperatingSystem.IsMacOS())
        {
            return;
        }

        signal(SigChld, 0);
        var children = 1u << (SigChld - 1);
        pthread_sigmask(Unblock, ref children, 0);
    }

    [DllImport("libc")]
    private static extern nint signal(int number, nint handler);

    // macOS: sigset_t is 32 bits.
    [DllImport("libc")]
    private static extern int pthread_sigmask(int how, ref uint signals, nint before);
}
