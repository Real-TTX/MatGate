using System.ComponentModel;
using System.Diagnostics;

namespace Matgate.Agent;

// The agent shows the screen and takes the mouse and keys: it runs at the normal priority. The logon task of a user agent
// ran it at Task Scheduler's default 7 ("below normal") until the task said otherwise, and a busy computer (a build, tests)
// then starved the picture (14.12.2026: matgate-agent.exe at BelowNormal on the owner's PC). A class above normal stays.
public static class ProcessPriority
{
    // The class to set for the current one, or null when it stays.
    public static ProcessPriorityClass? Raised(ProcessPriorityClass current) =>
        current is ProcessPriorityClass.Idle or ProcessPriorityClass.BelowNormal ? ProcessPriorityClass.Normal : null;

    // Raises this process to the normal class when it runs below it; never throws. Returns the class before when it changed it.
    public static ProcessPriorityClass? EnsureNormal()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            using var process = Process.GetCurrentProcess();
            var before = process.PriorityClass;
            if (Raised(before) is not { } normal)
            {
                return null;
            }

            process.PriorityClass = normal;
            return before;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }
}
