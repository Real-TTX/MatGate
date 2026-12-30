using Matgate.Agent.Screen;

namespace Matgate.Agent.Unix.Screen;

// A Mac's monitor in another of its modes - what "automatic" asks for, as on Windows: the largest mode that
// fits into the viewer's window. A mode is a size in pixels and a size in points; a Retina mode has twice as
// many pixels as points, so the same pixels come as a large or as a small desktop. Of the modes with the
// pixels asked for, the one as large as what the monitor was set to before is taken, so the desktop keeps the
// size of its text. The main monitor does better: one made in exactly the viewer's size stands in for it
// (MacVirtualDisplay), and the modes are for a resolution chosen by hand. The change belongs to this process: macOS puts the mode back when the process ends (and
// when Restore asks for what is set in the system's settings).
internal sealed unsafe class MacDisplay : IDisplayControl
{
    // Changed by Apply and Restore: whoever keeps a list of the monitors makes a new one.
    public static int Changes;

    // The mode each monitor had before it was changed here.
    private readonly Dictionary<uint, Mode> _saved = [];

    private readonly record struct Mode(nint Handle, int Width, int Height, int PointWidth, int PointHeight, double Refresh, bool Usable)
    {
        public double Scale => PointWidth > 0 ? (double)Width / PointWidth : 1;
    }

    // The monitor made in the viewer's size, and the real one it stands in for.
    private MacVirtualDisplay? _made;
    private uint _real;
    private bool _failed;

    // Only the main monitor: the one made takes its place. It has one pixel to a point, right for a phone or a tablet; a computer's large window on a Retina Mac would show tiny
    // text with it - there that monitor's own modes are better.
    public bool TakesAnySize(MonitorInfo monitor, int width, int height) =>
        monitor.Primary && !_failed && MacVirtualDisplay.Available && (width < 2048 || height < 1200 || (Current(IdOf(monitor))?.Scale ?? 1) < 1.5);

    public bool ApplyAnySize(MonitorInfo monitor, int width, int height)
    {
        try
        {
            if (_made is not null)
            {
                if (_made.Resize(width, height))
                {
                    return true;
                }
            }
            else
            {
                var real = IdOf(monitor);
                if (_saved.Remove(real))
                {
                    Mac.CGRestorePermanentDisplayConfiguration();
                }

                _made = MacVirtualDisplay.Create(real, width, height);
                if (_made is not null)
                {
                    _real = real;
                    MacScreenStream.Move(real, _made.Id);
                    return true;
                }
            }

            _failed = true;
            Unmake();
            return false;
        }
        finally
        {
            Interlocked.Increment(ref Changes);
        }
    }

    // The real monitor is back in its place.
    private void Unmake()
    {
        if (_made is { } made)
        {
            _made = null;
            MacScreenStream.Move(made.Id, _real);
            made.Dispose();
            Interlocked.Increment(ref Changes);
        }
    }

    public IReadOnlyList<(int Width, int Height)> Modes(MonitorInfo monitor)
    {
        var id = IdOf(monitor);
        // Not the ones that are only there with more pixels to a point than the monitor has now: on an ordinary monitor 2048x1152 would be a desktop of 1024x576, everything huge.
        var most = (_saved.TryGetValue(id, out var saved) ? saved.Scale : Current(id)?.Scale ?? 1) + 0.1;
        var sizes = WithModes(id, modes => modes
            .Where(mode => mode.Usable && mode.Width >= 800 && mode.Height >= 600 && mode.Scale <= most)
            .Select(mode => (mode.Width, mode.Height))
            .ToHashSet());
        if (_made is null)
        {
            sizes.Add((monitor.Width, monitor.Height));
        }

        return sizes.OrderByDescending(size => size.Width).ThenByDescending(size => size.Height).ToList();
    }

    public (int Width, int Height) Saved(MonitorInfo monitor)
    {
        if (_saved.TryGetValue(IdOf(monitor), out var saved))
        {
            return (saved.Width, saved.Height);
        }

        return Current(IdOf(monitor)) is { } now ? (now.Width, now.Height) : (monitor.Width, monitor.Height);
    }

    public bool Apply(MonitorInfo monitor, int width, int height)
    {
        var id = IdOf(monitor);
        Unmake();
        if (Current(id) is not { } now)
        {
            return false;
        }

        if (!_saved.TryGetValue(id, out var saved))
        {
            saved = now;
        }

        var status = WithModes(id, modes =>
        {
            var candidates = modes.Where(mode => mode.Usable && mode.Width == width && mode.Height == height).ToList();
            if (candidates.Count == 0)
            {
                return -1;
            }

            var chosen = candidates
                .OrderBy(mode => Math.Abs(mode.Scale - saved.Scale))
                .ThenBy(mode => Math.Abs(mode.Refresh - now.Refresh))
                .ThenByDescending(mode => mode.Refresh)
                .First();
            return Mac.CGDisplaySetDisplayMode(id, chosen.Handle, 0);
        });
        if (status != 0)
        {
            AgentLog.Write($"Screen: macOS did not switch display {id} to {width}x{height} ({status}).");
            return false;
        }

        _saved[id] = saved;
        Interlocked.Increment(ref Changes);
        return true;
    }

    public void Restore(MonitorInfo monitor)
    {
        Unmake();
        if (_saved.Remove(IdOf(monitor)))
        {
            // What the person set in the system's settings, for every monitor.
            Mac.CGRestorePermanentDisplayConfiguration();
            Interlocked.Increment(ref Changes);
        }
    }

    public static (int Width, int Height) PixelsOf(uint id) => Current(id) is { } now ? (now.Width, now.Height) : (0, 0);

    public static bool Set(uint id, int width, int height) => WithModes(id, modes =>
        modes.Where(mode => mode.Usable && mode.Width == width && mode.Height == height).OrderBy(mode => mode.Scale).Select(mode => mode.Handle).FirstOrDefault() is not 0 and var mode
        && Mac.CGDisplaySetDisplayMode(id, mode, 0) == 0);

    // What the probe says: every mode a monitor has, and which one it is in.
    public static IEnumerable<string> Describe(uint id)
    {
        var now = Current(id);
        return WithModes(id, modes => modes
            .Where(mode => mode.Usable)
            .OrderByDescending(mode => mode.Width).ThenByDescending(mode => mode.Height).ThenBy(mode => mode.Scale)
            .Select(mode => $"{mode.Width}x{mode.Height}" + (mode.Scale > 1.5 ? " (Retina)" : "") + (now is { } current && current.Width == mode.Width && current.Height == mode.Height && current.PointWidth == mode.PointWidth ? " (now)" : ""))
            .Distinct()
            .ToList());
    }

    private uint IdOf(MonitorInfo monitor)
    {
        if (_made is not null && monitor.Primary)
        {
            return _real;
        }

        var monitors = MacMonitors.List();
        return monitors.FirstOrDefault(each => each.Info.Index == monitor.Index)?.Id ?? monitors[0].Id;
    }

    private static Mode? Current(uint id)
    {
        var mode = Mac.CGDisplayCopyDisplayMode(id);
        if (mode == 0)
        {
            return null;
        }

        try
        {
            return Read(mode);
        }
        finally
        {
            Mac.CGDisplayModeRelease(mode);
        }
    }

    // The monitor's modes, Retina ones included, while the list that holds them is alive.
    private static T WithModes<T>(uint id, Func<List<Mode>, T> use)
    {
        var key = Mac.GraphicsConstant("kCGDisplayShowDuplicateLowResolutionModes");
        var options = key == 0 ? 0 : Mac.Dictionary(key, Mac.True);
        var array = Mac.CGDisplayCopyAllDisplayModes(id, options);
        if (options != 0)
        {
            Mac.CFRelease(options);
        }

        try
        {
            var modes = new List<Mode>();
            var count = array == 0 ? 0 : Mac.CFArrayGetCount(array);
            for (nint index = 0; index < count; index++)
            {
                modes.Add(Read(Mac.CFArrayGetValueAtIndex(array, index)));
            }

            return use(modes);
        }
        finally
        {
            if (array != 0)
            {
                Mac.CFRelease(array);
            }
        }
    }

    private static Mode Read(nint mode) => new(
        mode,
        (int)Mac.CGDisplayModeGetPixelWidth(mode),
        (int)Mac.CGDisplayModeGetPixelHeight(mode),
        (int)Mac.CGDisplayModeGetWidth(mode),
        (int)Mac.CGDisplayModeGetHeight(mode),
        Mac.CGDisplayModeGetRefreshRate(mode),
        Mac.CGDisplayModeIsUsableForDesktopGUI(mode) != 0);
}
