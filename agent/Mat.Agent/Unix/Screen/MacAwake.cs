using System.Runtime.InteropServices;
using Matgate.Agent.Screen;

namespace Matgate.Agent.Unix.Screen;

// The Mac's screen, awake: one that sleeps is no monitor to macOS - there is nothing to show, and changes to the monitors wait until it wakes.
internal static class MacAwake
{
    private const string IoKit = "/System/Library/Frameworks/IOKit.framework/IOKit";
    private const uint On = 255;

    // As a key pressed at the Mac would.
    public static void Wake() => Named(name => _ = IOPMAssertionDeclareUserActivity(name, 0, out _));

    // Wakes it and keeps it awake until disposed (or this process ends).
    public static IDisposable Keep()
    {
        uint held = 0;
        Wake();
        Named(name =>
        {
            var kind = Mac.Text("PreventUserIdleDisplaySleep");
            try
            {
                _ = IOPMAssertionCreateWithName(kind, On, name, out held);
            }
            finally
            {
                Mac.CFRelease(kind);
            }
        });
        return new Hold(held);
    }

    private static void Named(Action<nint> use)
    {
        var name = Mac.Text("MatGate shows this screen");
        try
        {
            use(name);
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            AgentLog.Write("Screen: the Mac's screen cannot be kept awake - " + exception.Message);
        }
        finally
        {
            Mac.CFRelease(name);
        }
    }

    private sealed class Hold(uint assertion) : IDisposable
    {
        private uint _assertion = assertion;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _assertion, 0) is > 0 and var held)
            {
                _ = IOPMAssertionRelease(held);
            }
        }
    }

    [DllImport(IoKit)]
    private static extern int IOPMAssertionDeclareUserActivity(nint name, int kind, out uint assertion);

    [DllImport(IoKit)]
    private static extern int IOPMAssertionCreateWithName(nint kind, uint level, nint name, out uint assertion);

    [DllImport(IoKit)]
    private static extern int IOPMAssertionRelease(uint assertion);
}
