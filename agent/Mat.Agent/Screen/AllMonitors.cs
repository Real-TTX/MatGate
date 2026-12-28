using Mat.Remote.Contracts.Desk;

namespace Matgate.Agent.Screen;

// All monitors of the machine as one picture (docs/thixdesk-plan.md, Desk-API "Alle Bildschirme"): where each one is in that picture, and where a point of the picture is on the
// desktop. The picture is the smallest rectangle around all monitors, one pixel of it is one pixel of the monitor it shows; what no monitor covers is black.
public sealed class AllMonitorsLayout
{
    public const string Name = "ALL";

    private AllMonitorsLayout(IReadOnlyList<MonitorInfo> monitors)
    {
        Monitors = monitors;
        var left = monitors.Min(monitor => monitor.Left);
        var top = monitors.Min(monitor => monitor.Top);
        Picture = new MonitorInfo(ScreenFrames.AllMonitors, Name, left, top,
            monitors.Max(monitor => monitor.Left + monitor.Width) - left, monitors.Max(monitor => monitor.Top + monitor.Height) - top, false);
    }

    // The monitors in the picture, with their places on the desktop.
    public IReadOnlyList<MonitorInfo> Monitors { get; }

    // The whole picture as a "monitor": its index is ScreenFrames.AllMonitors, its place the top left corner of the rectangle around all monitors (often negative).
    public MonitorInfo Picture { get; }

    // Null when there are not at least two different monitors (two that show the same - a cloned desktop - are one).
    public static AllMonitorsLayout? Of(IReadOnlyList<MonitorInfo> monitors)
    {
        var different = Different(monitors);
        return different.Count < 2 ? null : new AllMonitorsLayout(different);
    }

    public static bool Offered(IReadOnlyList<MonitorInfo> monitors) => Different(monitors).Count >= 2;

    private static List<MonitorInfo> Different(IReadOnlyList<MonitorInfo> monitors) =>
        monitors.Where(monitor => monitor.Width > 0 && monitor.Height > 0).DistinctBy(monitor => (monitor.Left, monitor.Top, monitor.Width, monitor.Height)).ToList();

    // Where a monitor's top left corner is in the picture.
    public (int X, int Y) PlaceOf(MonitorInfo monitor) => (monitor.Left - Picture.Left, monitor.Top - Picture.Top);

    // Each monitor's part of the picture when that is made as large as width x height (the tiles look for changes in each on its own).
    public IReadOnlyList<(int X, int Y, int Width, int Height)> Areas(int width, int height) => Monitors.Select(monitor =>
    {
        var (x, y) = PlaceOf(monitor);
        var left = (int)((long)x * width / Picture.Width);
        var top = (int)((long)y * height / Picture.Height);
        var right = Math.Min(width, (int)Math.Ceiling((double)(x + monitor.Width) * width / Picture.Width));
        var bottom = Math.Min(height, (int)Math.Ceiling((double)(y + monitor.Height) * height / Picture.Height));
        return (left, top, right - left, bottom - top);
    }).ToList();

    // A point of the picture as a point of the desktop. One that no monitor shows (monitors of different heights leave such corners) is taken to the nearest monitor's edge:
    // a pointer cannot be anywhere else.
    public (int X, int Y) ToDesktop(int x, int y)
    {
        x += Picture.Left;
        y += Picture.Top;
        var best = (X: x, Y: y);
        var nearest = long.MaxValue;
        foreach (var monitor in Monitors)
        {
            var insideX = Math.Clamp(x, monitor.Left, monitor.Left + monitor.Width - 1);
            var insideY = Math.Clamp(y, monitor.Top, monitor.Top + monitor.Height - 1);
            var distance = ((long)(x - insideX) * (x - insideX)) + ((long)(y - insideY) * (y - insideY));
            if (distance < nearest)
            {
                nearest = distance;
                best = (insideX, insideY);
            }
        }

        return best;
    }
}

// Monitors a system places in points while their pictures are in pixels (macOS: two pixels a point on a Retina display, one on another): places in pixels that keep the arrangement and
// never overlap. Where all have the same scale these are simply the points times that scale.
public static class MonitorArrangement
{
    public readonly record struct Placed(double X, double Y, double Width, double Height, double Scale, int PixelWidth, int PixelHeight, bool Primary);

    // The top left corner of each monitor in pixels; the primary one keeps its own (0, 0 on a Mac).
    public static IReadOnlyList<(int Left, int Top)> InPixels(IReadOnlyList<Placed> monitors)
    {
        var lefts = Axis(monitors, monitor => monitor.X, monitor => monitor.Width, monitor => monitor.PixelWidth);
        var tops = Axis(monitors, monitor => monitor.Y, monitor => monitor.Height, monitor => monitor.PixelHeight);
        var primary = Math.Max(0, monitors.ToList().FindIndex(monitor => monitor.Primary));
        if (monitors.Count == 0)
        {
            return [];
        }

        var shiftX = Math.Round(monitors[primary].X * monitors[primary].Scale) - lefts[primary];
        var shiftY = Math.Round(monitors[primary].Y * monitors[primary].Scale) - tops[primary];
        return Enumerable.Range(0, monitors.Count).Select(i => ((int)Math.Round(lefts[i] + shiftX), (int)Math.Round(tops[i] + shiftY))).ToList();
    }

    // Along one axis: a monitor starts behind every monitor that ends before it (with the gap between them), else as far from the first edge as it is in points.
    private static double[] Axis(IReadOnlyList<Placed> monitors, Func<Placed, double> start, Func<Placed, double> length, Func<Placed, int> pixels)
    {
        var places = new double[monitors.Count];
        if (monitors.Count == 0)
        {
            return places;
        }

        var first = monitors.Min(start);
        foreach (var i in Enumerable.Range(0, monitors.Count).OrderBy(i => start(monitors[i])))
        {
            var place = (start(monitors[i]) - first) * monitors[i].Scale;
            var behind = false;
            for (var j = 0; j < monitors.Count; j++)
            {
                var gap = start(monitors[i]) - (start(monitors[j]) + length(monitors[j]));
                if (j == i || gap < -0.5)
                {
                    continue;
                }

                var after = places[j] + pixels(monitors[j]) + (Math.Max(0, gap) * monitors[i].Scale);
                place = behind ? Math.Max(place, after) : after;
                behind = true;
            }

            places[i] = place;
        }

        return places;
    }
}

// The captures of all monitors as one source of pictures. Each monitor is captured as it is alone; what changed is copied to its place in one large picture. A monitor that cannot be
// captured (it sleeps, or hangs on a graphics card this process cannot use) stays black and is tried again now and then - the others are shown meanwhile.
internal sealed unsafe class AllMonitorsSource : IScreenSource
{
    // How long a new picture waits for the monitors that have not shown anything yet.
    private const int FirstPictureWait = 500;
    private const int RetryAfter = 2000;

    private sealed class Part(MonitorInfo monitor)
    {
        public MonitorInfo Monitor = monitor;
        public IScreenSource? Source;
        public long RetryAt;
        public bool Shown;
        public readonly PointerState Pointer = new();
    }

    private readonly List<Part> _parts;
    private readonly Func<int, IScreenSource> _open;
    private readonly Func<Exception, bool> _isCaptureFailure;
    private readonly bool _sourceWaits;
    private readonly int _slice;
    private readonly byte[] _picture;
    private readonly int _pitch;
    private readonly long _firstPictureBy;
    private bool _complete;
    private bool _changed;
    private int _active;
    private int _pointerOn = -1;
    private byte[]? _shape;

    // `open` captures one monitor; `sourceWaits`: a capture that is asked with a timeout wakes up as soon as something changed (else this one sleeps between two rounds).
    // Throws what the first monitor threw when none can be captured.
    public AllMonitorsSource(AllMonitorsLayout wanted, Func<int, IScreenSource> open, Func<Exception, bool> isCaptureFailure, bool sourceWaits = true, int slice = 10)
    {
        _open = open;
        _isCaptureFailure = isCaptureFailure;
        _sourceWaits = sourceWaits;
        _slice = slice;
        _parts = wanted.Monitors.Select(monitor => new Part(monitor)).ToList();
        Exception? first = null;
        try
        {
            foreach (var part in _parts)
            {
                try
                {
                    part.Source = Opened(part.Monitor.Index);
                    // The capture knows the picture's size best; the place is the list's.
                    part.Monitor = part.Monitor with { Width = part.Source.Monitor.Width, Height = part.Source.Monitor.Height };
                }
                catch (Exception exception) when (isCaptureFailure(exception))
                {
                    first ??= exception;
                    NotShown(part, exception);
                }
            }

            if (_parts.All(part => part.Source is null))
            {
                throw first ?? new InvalidOperationException("This machine shows no screen right now.");
            }

            Layout = AllMonitorsLayout.Of(_parts.Select(part => part.Monitor).ToList()) ?? throw new InvalidOperationException("The monitors changed.");
            _pitch = Monitor.Width * 4;
            _picture = new byte[checked(_pitch * Monitor.Height)];
            _firstPictureBy = Environment.TickCount64 + FirstPictureWait;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public AllMonitorsLayout Layout { get; }

    public MonitorInfo Monitor => Layout.Picture;

    private IScreenSource Opened(int index)
    {
        var source = _open(index);
        if (source.Monitor.Index == index)
        {
            return source;
        }

        // A capture takes the first monitor when the one asked for is gone.
        source.Dispose();
        throw new InvalidOperationException("The monitor is gone.");
    }

    private static void NotShown(Part part, Exception exception)
    {
        part.RetryAt = Environment.TickCount64 + RetryAfter;
        AgentLog.WriteLimited("screen-all-" + part.Monitor.Index, $"Screen: monitor {part.Monitor.Index + 1} ({part.Monitor.Name}) stays black in the picture of all monitors - {exception.Message}");
    }

    public Grab Next(int timeout, PointerState pointer, Action<nint, int> image)
    {
        var deadline = Environment.TickCount64 + timeout;
        while (true)
        {
            for (var i = 0; i < _parts.Count; i++)
            {
                if (!Ask(i, 0, pointer))
                {
                    return Grab.Lost;
                }
            }

            var now = Environment.TickCount64;
            _complete |= now >= _firstPictureBy || _parts.All(part => part.Shown || part.Source is null);
            if (_changed && _complete)
            {
                _changed = false;
                fixed (byte* pixels = _picture)
                {
                    image((nint)pixels, _pitch);
                }

                return Grab.Image;
            }

            if (pointer.Moved || pointer.Shape is not null)
            {
                return Grab.PointerOnly;
            }

            var left = deadline - now;
            if (left <= 0)
            {
                return Grab.Nothing;
            }

            // Where something changed last, something changes next, mostly: that monitor is waited for, the others are looked at in between.
            var wait = (int)Math.Min(left, _slice);
            if (!_sourceWaits || _parts[_active].Source is null)
            {
                Thread.Sleep(wait);
            }
            else if (!Ask(_active, wait, pointer))
            {
                return Grab.Lost;
            }
        }
    }

    // One monitor: a new picture goes to its place, its pointer into the picture's. False when everything has to be captured afresh.
    private bool Ask(int index, int timeout, PointerState pointer)
    {
        var part = _parts[index];
        if (part.Source is null && !Retry(part))
        {
            return false;
        }

        if (part.Source is not { } source)
        {
            return true;
        }

        var own = part.Pointer;
        (own.HotX, own.HotY, own.Moved, own.Shape) = (pointer.HotX, pointer.HotY, false, null);
        var (left, top) = Layout.PlaceOf(part.Monitor);
        var grab = source.Next(timeout, own, (pixels, pitch) => Copy((byte*)pixels, pitch, left, top, part.Monitor.Width, part.Monitor.Height));
        if (grab == Grab.Lost)
        {
            return false;
        }

        if (grab == Grab.Image)
        {
            part.Shown = true;
            _changed = true;
            _active = index;
        }

        if (own.Shape is { } shape && (_shape is null || !shape.AsSpan().SequenceEqual(_shape) || (own.HotX, own.HotY) != (pointer.HotX, pointer.HotY)))
        {
            // Every monitor reports the same new shape: said once.
            _shape = shape;
            pointer.Shape = shape;
            (pointer.HotX, pointer.HotY) = (own.HotX, own.HotY);
        }

        if (own.Moved && own.Visible)
        {
            _pointerOn = index;
            (pointer.X, pointer.Y, pointer.Visible, pointer.Moved) = (left + own.X, top + own.Y, true, true);
        }
        else if (own.Moved && (_pointerOn == index || _pointerOn < 0))
        {
            // Only the monitor the pointer was on can say that it is gone; the others never had it.
            _pointerOn = -1;
            (pointer.Visible, pointer.Moved) = (false, true);
        }

        return true;
    }

    // A monitor that could not be captured, once more. False when it is there with another size: the whole picture is laid out again.
    private bool Retry(Part part)
    {
        if (Environment.TickCount64 < part.RetryAt)
        {
            return true;
        }

        try
        {
            var source = Opened(part.Monitor.Index);
            if ((source.Monitor.Width, source.Monitor.Height) != (part.Monitor.Width, part.Monitor.Height))
            {
                source.Dispose();
                return false;
            }

            part.Source = source;
        }
        catch (Exception exception) when (_isCaptureFailure(exception))
        {
            NotShown(part, exception);
        }

        return true;
    }

    private void Copy(byte* pixels, int pitch, int left, int top, int width, int height)
    {
        for (var row = 0; row < height; row++)
        {
            new ReadOnlySpan<byte>(pixels + ((long)row * pitch), width * 4).CopyTo(_picture.AsSpan((int)(((long)(top + row) * _pitch) + (left * 4)), width * 4));
        }
    }

    public void Dispose()
    {
        foreach (var part in _parts)
        {
            part.Source?.Dispose();
            part.Source = null;
        }
    }
}
