using System.Text;
using Matgate.Agent.Screen;

namespace Matgate.Agent.Unix.Screen;

// A Mac's monitors. macOS places them in points, a picture is in pixels (twice as many on a Retina
// display): a monitor is listed in pixels, and with how many pixels make a point.
internal sealed record MacMonitor(uint Id, MonitorInfo Info, CGRect Points, double Scale);

internal static unsafe class MacMonitors
{
    public static IReadOnlyList<MacMonitor> List()
    {
        var ids = stackalloc uint[16];
        if (Mac.CGGetActiveDisplayList(16, ids, out var count) == 0 && count == 0 && Mac.CGGetOnlineDisplayList(16, ids, out var asleep) == 0 && asleep > 0)
        {
            // The screen sleeps: woken, it is a monitor again a moment later.
            MacAwake.Wake();
            for (var wait = 0; wait < 60 && Mac.CGGetActiveDisplayList(16, ids, out count) == 0 && count == 0; wait++)
            {
                Mac.CFRunLoopRunInMode(Mac.DefaultRunLoopMode, 0.01, 0);
                Thread.Sleep(40);
            }
        }

        if (count == 0)
        {
            throw new InvalidOperationException("The Mac names no monitor - the agent is not in a session that has a screen.");
        }

        var main = Mac.CGMainDisplayID();
        var list = new List<MacMonitor>();
        for (var i = 0; i < count; i++)
        {
            if (MacVirtualDisplay.IsGone(ids[i]))
            {
                continue;
            }

            var points = Mac.CGDisplayBounds(ids[i]);
            var width = points.Width;
            var height = points.Height;
            var mode = Mac.CGDisplayCopyDisplayMode(ids[i]);
            if (mode != 0)
            {
                width = Mac.CGDisplayModeGetPixelWidth(mode);
                height = Mac.CGDisplayModeGetPixelHeight(mode);
                Mac.CGDisplayModeRelease(mode);
            }

            if (width < 1 || height < 1 || points.Width < 1)
            {
                continue;
            }

            var scale = width / points.Width;
            list.Add(new MacMonitor(ids[i], new MonitorInfo(0, ids[i] == main ? "Main display" : "Display " + (i + 1), (int)Math.Round(points.X * scale), (int)Math.Round(points.Y * scale), (int)width, (int)height, ids[i] == main), points, scale));
        }

        if (list.Count == 0)
        {
            throw new InvalidOperationException("The Mac names no monitor with a size.");
        }

        // The places in pixels: with a Retina display beside another one, points times each one's own scale would lay one over the other - and a click on the one would land on the other.
        var places = MonitorArrangement.InPixels(list.Select(monitor => new MonitorArrangement.Placed(monitor.Points.X, monitor.Points.Y, monitor.Points.Width, monitor.Points.Height, monitor.Scale,
            monitor.Info.Width, monitor.Info.Height, monitor.Info.Primary)).ToList());
        list = list.Select((monitor, index) => monitor with { Info = monitor.Info with { Left = places[index].Left, Top = places[index].Top } }).ToList();
        return list.OrderByDescending(monitor => monitor.Info.Primary).Select((monitor, index) => monitor with { Info = monitor.Info with { Index = index } }).ToList();
    }
}

// One monitor of a Mac as pictures, from the stream of its display (MacScreenStream says why a stream).
internal sealed unsafe class MacCapture : IScreenSource
{
    private static readonly byte[] Arrow = MakeArrow();
    private readonly MacMonitor _monitor;
    private readonly MacScreenStream _stream;
    private long _seen;
    private long _sizeCheckedAt;
    private bool _shapeSent;
    private bool _disposed;
    private int _pointerX = int.MinValue;
    private int _pointerY = int.MinValue;

    public MacCapture(int monitor)
    {
        if (Mac.CGPreflightScreenCaptureAccess() == 0)
        {
            // Asks once: macOS shows where the permission is given.
            Mac.CGRequestScreenCaptureAccess();
            throw new InvalidOperationException("macOS does not let the agent see the screen: allow it under System Settings > Privacy & Security > Screen Recording.");
        }

        var monitors = MacMonitors.List();
        _monitor = monitors[Math.Clamp(monitor, 0, monitors.Count - 1)];
        if (!MacScreenKit.IsAvailable)
        {
            throw new InvalidOperationException("This Mac has no ScreenCaptureKit - its screen needs macOS 13 or later.");
        }

        Monitor = _monitor.Info;
        _stream = MacScreenStream.Open(_monitor.Id, Monitor.Width, Monitor.Height);
        try
        {
            // The first picture in this size (one of the size before may still be there): only then the screen can be shown.
            var deadline = Environment.TickCount64 + 5000;
            long seen = 0;
            for (var there = false; !there;)
            {
                var left = deadline - Environment.TickCount64;
                if (left <= 0)
                {
                    throw new InvalidOperationException("macOS gave no picture of the screen. If the Mac asks whether its screen may be recorded, click Allow there and connect again.");
                }

                var before = seen;
                _stream.Take(ref seen, (int)left, (_, _, width, height) => there = (width, height) == (Monitor.Width, Monitor.Height));
                _seen = before;
            }
        }
        catch
        {
            _stream.Release();
            throw;
        }
    }

    public MonitorInfo Monitor { get; }

    public Grab Next(int timeout, PointerState pointer, Action<nint, int> image)
    {
        var deadline = Environment.TickCount64 + timeout;
        while (true)
        {
            var moved = UpdatePointer(pointer);
            var now = Environment.TickCount64;
            if (now - _sizeCheckedAt >= 250)
            {
                // The stream goes on in its own size when the monitor changes its mode.
                _sizeCheckedAt = now;
                if (!MacMonitors.List().Any(monitor => monitor.Id == _monitor.Id && monitor.Info.Width == Monitor.Width && monitor.Info.Height == Monitor.Height))
                {
                    return Grab.Lost;
                }
            }

            var shown = false;
            var left = deadline - now;
            _stream.Take(ref _seen, moved ? 0 : (int)Math.Clamp(left, 0, 15), (pixels, pitch, width, height) =>
            {
                if ((width, height) == (Monitor.Width, Monitor.Height))
                {
                    image(pixels, pitch);
                    shown = true;
                }
            });
            if (shown)
            {
                return Grab.Image;
            }

            if (moved || left <= 0)
            {
                return moved ? Grab.PointerOnly : Grab.Nothing;
            }
        }
    }

    private bool UpdatePointer(PointerState pointer)
    {
        var changed = false;
        if (!_shapeSent)
        {
            // The picture has no pointer in it, and the pointer's real shape is the window server's secret: an arrow.
            _shapeSent = true;
            pointer.Shape = Arrow;
            pointer.HotX = 0;
            pointer.HotY = 0;
            pointer.Visible = true;
            pointer.Moved = true;
            changed = true;
        }

        var found = Mac.CGEventCreate(0);
        if (found == 0)
        {
            return changed;
        }

        var place = Mac.CGEventGetLocation(found);
        Mac.CFRelease(found);
        var x = (int)Math.Round((place.X - _monitor.Points.X) * _monitor.Scale);
        var y = (int)Math.Round((place.Y - _monitor.Points.Y) * _monitor.Scale);
        if (x != _pointerX || y != _pointerY)
        {
            (_pointerX, _pointerY) = (x, y);
            pointer.X = x;
            pointer.Y = y;
            pointer.Visible = x >= 0 && y >= 0 && x < Monitor.Width && y < Monitor.Height;
            pointer.Moved = true;
            changed = true;
        }

        return changed;
    }

    private static byte[] MakeArrow()
    {
        string[] rows =
        [
            "X           ", "XX          ", "X.X         ", "X..X        ", "X...X       ", "X....X      ", "X.....X     ",
            "X......X    ", "X.......X   ", "X........X  ", "X.........X ", "X......XXXXX", "X...X..X    ", "X..X X..X   ",
            "X.X  X..X   ", "XX    X..X  ", "X     X..X  ", "       XX   ",
        ];
        var bgra = new byte[12 * rows.Length * 4];
        for (var y = 0; y < rows.Length; y++)
        {
            for (var x = 0; x < 12; x++)
            {
                var at = (y * 12 + x) * 4;
                var colour = rows[y][x] switch { 'X' => (byte)0, '.' => (byte)255, _ => (byte)0 };
                bgra[at] = bgra[at + 1] = bgra[at + 2] = colour;
                bgra[at + 3] = rows[y][x] == ' ' ? (byte)0 : (byte)255;
            }
        }

        return PngWriter.FromBgra(bgra, 12, rows.Length);
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            _stream.Release();
        }
    }
}

// The Mac's pasteboard, text in both directions. It says how often it changed; the agent asks twice a second.
internal sealed class MacClipboard : IClipboardBridge
{
    private readonly Thread _thread;
    private readonly object _gate = new();
    private volatile bool _running = true;
    private long _seen = -1;

    public MacClipboard()
    {
        System.Runtime.InteropServices.NativeLibrary.TryLoad(Mac.AppKit, out _);
        _thread = new Thread(Watch) { IsBackground = true, Name = "Matgate clipboard" };
        _thread.Start();
    }

    public event Action<ClipContent>? Changed;

    public Task SetAsync(ClipContent content)
    {
        if (content.Kind != "text")
        {
            return Task.FromException(new InvalidOperationException("Only text can be pasted to a Mac yet."));
        }

        lock (_gate)
        {
            var pool = Mac.objc_autoreleasePoolPush();
            try
            {
                var board = Board();
                Mac.Send(board, Mac.sel_registerName("clearContents"));
                Mac.Send(board, Mac.sel_registerName("setString:forType:"), Text(content.Text ?? ""), Text("public.utf8-plain-text"));
                _seen = Mac.Send(board, Mac.sel_registerName("changeCount"));
            }
            finally
            {
                Mac.objc_autoreleasePoolPop(pool);
            }
        }

        return Task.CompletedTask;
    }

    private void Watch()
    {
        while (_running)
        {
            try
            {
                string? copied = null;
                lock (_gate)
                {
                    var pool = Mac.objc_autoreleasePoolPush();
                    try
                    {
                        var board = Board();
                        var count = (long)Mac.Send(board, Mac.sel_registerName("changeCount"));
                        if (_seen < 0)
                        {
                            // What was there before the viewer came is not news.
                            _seen = count;
                        }
                        else if (count != _seen)
                        {
                            _seen = count;
                            var text = Mac.Send(board, Mac.sel_registerName("stringForType:"), Text("public.utf8-plain-text"));
                            if (text != 0)
                            {
                                copied = System.Runtime.InteropServices.Marshal.PtrToStringUTF8(Mac.Send(text, Mac.sel_registerName("UTF8String")));
                            }
                        }
                    }
                    finally
                    {
                        Mac.objc_autoreleasePoolPop(pool);
                    }
                }

                if (!string.IsNullOrEmpty(copied))
                {
                    Changed?.Invoke(new ClipContent("text", Text: copied));
                }
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                AgentLog.Write("Clipboard: " + exception.Message);
                return;
            }

            Thread.Sleep(500);
        }
    }

    private static nint Board() => Mac.Send(Mac.objc_getClass("NSPasteboard"), Mac.sel_registerName("generalPasteboard"));

    private static unsafe nint Text(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text + "\0");
        fixed (byte* start = bytes)
        {
            return Mac.Send(Mac.objc_getClass("NSString"), Mac.sel_registerName("stringWithUTF8String:"), (nint)start);
        }
    }

    public void Dispose()
    {
        _running = false;
        _thread.Join(TimeSpan.FromSeconds(1));
    }
}
