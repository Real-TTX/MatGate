using System.Collections.Concurrent;
using System.Diagnostics;
using Matgate.Agent.Screen;

namespace Matgate.Agent.Unix.Screen;

// A monitor that only exists while this process holds it, in any size: what a real one cannot be - as narrow and tall as a phone. The real monitor shows the same
// picture meanwhile (it mirrors this one), so the whole desktop, windows and all, is in the viewer's size. CoreGraphics makes it (CGVirtualDisplay - not in Apple's
// headers, there since macOS 11): where the classes are missing or it fails, the caller goes on with the real monitor's own modes.
//
// Seen on macOS 27: a monitor that is mirrored does not change its size, so the mirroring is let go for the change; and while the screen sleeps the window server
// puts every change off until it wakes, so the screen is woken first and kept awake. All of it belongs to this process: when it ends, even by a crash, macOS removes the monitor
// and the real one is as it was.
internal sealed unsafe class MacVirtualDisplay : IDisposable
{
    private const int ForThisProcess = 0;
    private static int _serial = Environment.ProcessId & 0xFFFF;

    private static readonly ConcurrentDictionary<uint, bool> Released = new();

    private readonly uint _real;
    private readonly (int Width, int Height) _before;
    private nint _display;
    private nint _queue;
    private int _answer;
    private int _width;
    private IDisposable? _awake;

    private MacVirtualDisplay(uint real) => (_real, _before) = (real, MacDisplay.PixelsOf(real));

    public uint Id { get; private set; }

    // For the probe on a Mac that is a virtual machine, where macOS refuses to mirror: the monitor made becomes the main one beside the real one.
    public static bool Beside { get; set; }

    // One that was let go. macOS removes it at once, but goes on naming it to the process that made it.
    public static bool IsGone(uint display) => Released.ContainsKey(display);

    public static bool Available { get; } =
        OperatingSystem.IsMacOS()
        && Mac.GraphicsConstant("kCGDisplayShowDuplicateLowResolutionModes") != 0
        && Mac.objc_getClass("CGVirtualDisplay") != 0
        && Mac.objc_getClass("CGVirtualDisplayDescriptor") != 0
        && Mac.objc_getClass("CGVirtualDisplaySettings") != 0
        && Mac.objc_getClass("CGVirtualDisplayMode") != 0;

    // Stands in for the main monitor `real` in this size; null when macOS does not do it (everything is as before then).
    public static MacVirtualDisplay? Create(uint real, int width, int height)
    {
        var made = new MacVirtualDisplay(real);
        var pool = Mac.objc_autoreleasePoolPush();
        try
        {
            made._awake = MacAwake.Keep();
            var step = !made.Make() ? "make it" : !made.Size(width, height) ? "give it its size" : !made.Mirror(width, height) ? "put it in the main monitor's place" : null;
            if (step is null)
            {
                return made;
            }

            AgentLog.Write($"Screen: a monitor of {width}x{height} for the viewer - macOS did not {step} (last answer {made._answer}).");
        }
        finally
        {
            Mac.objc_autoreleasePoolPop(pool);
        }

        made.Dispose();
        return null;
    }

    public bool Resize(int width, int height)
    {
        var pool = Mac.objc_autoreleasePoolPush();
        try
        {
            MacAwake.Wake();
            Mirroring(on: false);
            return Size(width, height) && Mirror(width, height);
        }
        finally
        {
            Mac.objc_autoreleasePoolPop(pool);
        }
    }

    private bool Make()
    {
        var descriptor = Mac.New("CGVirtualDisplayDescriptor");
        var name = Mac.Text("MatGate");
        try
        {
            _queue = Mac.dispatch_queue_create("Matgate display", 0);
            Mac.Call(descriptor, "setQueue:", _queue);
            Mac.Call(descriptor, "setName:", name);
            Mac.Call(descriptor, "setMaxPixelsWide:", AnySize.Longest);
            Mac.Call(descriptor, "setMaxPixelsHigh:", AnySize.Longest);
            Mac.Call(descriptor, "setVendorID:", 0x4D47);
            Mac.Call(descriptor, "setProductID:", 1);
            // One of its own each time: macOS refuses a second monitor with the numbers of one that is still going away.
            Mac.Call(descriptor, "setSerialNum:", Interlocked.Increment(ref _serial));
            Mac.Send(descriptor, Mac.sel_registerName("setSizeInMillimeters:"), new CGPoint { X = 600, Y = 600 });
            _display = Mac.Call(Mac.Call(Mac.objc_getClass("CGVirtualDisplay"), "alloc"), "initWithDescriptor:", descriptor);
        }
        finally
        {
            Mac.CFRelease(name);
            Mac.Call(descriptor, "release");
        }

        Id = _display == 0 ? 0 : (uint)Mac.Call(_display, "displayID");
        return Id != 0;
    }

    private bool Size(int width, int height)
    {
        _width = width;
        var mode = Mac.Send(Mac.Call(Mac.objc_getClass("CGVirtualDisplayMode"), "alloc"), Mac.sel_registerName("initWithWidth:height:refreshRate:"), (uint)width, (uint)height, 60.0);
        var settings = Mac.New("CGVirtualDisplaySettings");
        try
        {
            Mac.Call(settings, "setHiDPI:", 0);
            Mac.Call(settings, "setModes:", Mac.Call(Mac.objc_getClass("NSArray"), "arrayWithObject:", mode));
            if (!Mac.Yes(Mac.Call(_display, "applySettings:", settings)))
            {
                return false;
            }
        }
        finally
        {
            Mac.Call(settings, "release");
            Mac.Call(mode, "release");
        }

        // It is there when macOS lists it, a tenth of a second later as a rule.
        return Within(3000, Listed);
    }

    private bool Mirror(int width, int height) =>
        // Right after another change macOS refuses the next one for a moment.
        Within(2000, () => Mirroring(on: true)) && Within(2000, () =>
        {
            var bounds = Mac.CGDisplayBounds(Id);
            return Mac.CGMainDisplayID() == Id && (int)bounds.Width == width && (int)bounds.Height == height;
        });

    private bool Mirroring(bool on)
    {
        if (Mac.CGBeginDisplayConfiguration(out var change) != 0)
        {
            return false;
        }

        if (on)
        {
            // The main monitor's place is the origin: this one takes it.
            Mac.CGConfigureDisplayOrigin(change, Id, 0, 0);
        }

        if (Beside)
        {
            Mac.CGConfigureDisplayOrigin(change, _real, on ? _width : 0, 0);
        }

        if (!Beside && (_answer = Mac.CGConfigureDisplayMirrorOfDisplay(change, _real, on ? Id : 0)) != 0)
        {
            Mac.CGCancelDisplayConfiguration(change);
            return false;
        }

        _answer = Mac.CGCompleteDisplayConfiguration(change, ForThisProcess);
        return _answer == 0;
    }

    private bool Listed()
    {
        var ids = stackalloc uint[16];
        return Mac.CGGetOnlineDisplayList(16, ids, out var count) == 0 && new ReadOnlySpan<uint>(ids, (int)count).Contains(Id);
    }

    // CoreGraphics learns of a change from messages the thread has to fetch.
    private static bool Within(int milliseconds, Func<bool> done)
    {
        var clock = Stopwatch.StartNew();
        while (!done())
        {
            if (clock.ElapsedMilliseconds > milliseconds)
            {
                return false;
            }

            Mac.CFRunLoopRunInMode(Mac.DefaultRunLoopMode, 0.01, 0);
            Thread.Sleep(10);
        }

        return true;
    }

    public void Dispose()
    {
        var pool = Mac.objc_autoreleasePoolPush();
        try
        {
            if (_display != 0)
            {
                Within(1000, () => Mirroring(on: false));
                Mac.Call(_display, "release");
                _display = 0;
                Released[Id] = true;
                if (!Within(3000, () => Mac.CGMainDisplayID() != Id))
                {
                    AgentLog.Write("Screen: the monitor made for the viewer still is the main one; it goes when this process ends.");
                }

                // The real one may come out of the mirroring in another resolution than it went in.
                if (_before.Width > 0 && !Within(500, () => MacDisplay.PixelsOf(_real) == _before))
                {
                    Mac.CGRestorePermanentDisplayConfiguration();
                    if (!Within(2000, () => MacDisplay.PixelsOf(_real) == _before))
                    {
                        MacDisplay.Set(_real, _before.Width, _before.Height);
                        Within(1000, () => MacDisplay.PixelsOf(_real) == _before);
                    }
                }
            }

            if (_queue != 0)
            {
                Mac.dispatch_release(_queue);
                _queue = 0;
            }

            _awake?.Dispose();
            _awake = null;
        }
        finally
        {
            Mac.objc_autoreleasePoolPop(pool);
        }
    }
}
