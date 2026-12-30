using System.Diagnostics;
using Matgate.Agent.Screen;

namespace Matgate.Agent.Unix.Screen;

// What "screen-probe" tries on a Mac beyond the picture - the parts a machine without a Mac cannot try:
//   --windows   the list of windows, and bringing the one behind the front one to the front
//   --display   another mode of the main monitor, and back
//   --any-size  a monitor in a phone's size in its place, turned and back
//   --audio     a few seconds of the sound
//   --login-window  the way to the sign-in window's helper (as root, with "login-window" running)
internal static class MacProbe
{
    public static int Run(string[] args)
    {
        var failed = 0;
        if (args.Contains("--windows"))
        {
            failed += Windows();
        }

        if (args.Contains("--display"))
        {
            failed += Display();
        }

        if (args.Contains("--any-size"))
        {
            failed += AnySizes(capture: !args.Contains("--no-picture"), beside: args.Contains("--beside"));
        }

        if (args.Contains("--audio"))
        {
            failed += Audio();
        }

        if (args.Contains("--login-window"))
        {
            failed += LoginWindow();
        }

        return failed;
    }

    // The way to the sign-in window, as the service takes it (root, with "matgate-agent login-window" waiting):
    // the agent there starts the screen's helper, the helper connects back, and ends when it is let go.
    private static int LoginWindow()
    {
        var clock = Stopwatch.StartNew();
        var helper = 0;
        try
        {
            using (var link = new HostLink("screen", arguments =>
            {
                var process = MacLoginWindow.StartHelper(arguments);
                helper = process.Id;
                return process;
            }, null, _ => { }, () => { }))
            {
                link.EnsureStartedAsync().GetAwaiter().GetResult();
                Console.WriteLine($"login:    helper {helper} connected in {clock.ElapsedMilliseconds} ms (running: {link.IsRunning})");
            }

            var ended = false;
            for (var wait = 0; wait < 50 && !ended; wait++)
            {
                try
                {
                    using var still = Process.GetProcessById(helper);
                    ended = still.HasExited;
                }
                catch (ArgumentException)
                {
                    ended = true;
                }

                Thread.Sleep(ended ? 0 : 100);
            }

            Console.WriteLine($"login:    let go, the helper {(ended ? "ended" : "is still running")}");
            return ended ? 0 : 1;
        }
        catch (InvalidOperationException exception)
        {
            Console.WriteLine("login:    " + exception.Message);
            return 1;
        }
    }

    private static int Windows()
    {
        var list = new MacWindowList();
        foreach (var line in MacWindowList.Describe())
        {
            Console.WriteLine(line);
        }

        var windows = list.List();
        var behind = windows.FirstOrDefault(window => !window.Active && !window.Minimized);
        if (behind is null)
        {
            Console.WriteLine("activate: no second window to bring to the front");
            return 0;
        }

        var clock = Stopwatch.StartNew();
        var said = list.Activate(behind.Id);
        Thread.Sleep(700);
        var front = list.List().FirstOrDefault(window => window.Active);
        var ok = front?.Id == behind.Id;
        Console.WriteLine($"activate: {behind.Id} \"{behind.Title}\" -> {(said ? "done" : "refused")} in {clock.ElapsedMilliseconds} ms, in front now: {front?.Id} \"{front?.Title}\" ({(ok ? "ok" : "not the one")})");
        return ok ? 0 : 1;
    }

    private static int Display()
    {
        var monitor = ScreenPlatform.Current.Monitors()[0];
        var display = new MacDisplay();
        var modes = display.Modes(monitor);
        Console.WriteLine($"display:  {monitor.Width}x{monitor.Height}, can be " + string.Join(", ", modes.Select(Resolution.Text)));
        var other = modes.Where(mode => mode != (monitor.Width, monitor.Height)).OrderBy(mode => Math.Abs(mode.Width - monitor.Width)).FirstOrDefault();
        if (other == default)
        {
            Console.WriteLine("display:  no other mode to switch to");
            return 0;
        }

        var picked = Resolution.Pick(modes, other.Width, other.Height);
        var applied = display.Apply(monitor, other.Width, other.Height);
        Thread.Sleep(1500);
        var during = ScreenPlatform.Current.Monitors()[0];
        string capture;
        try
        {
            using var source = new MacCapture(0);
            capture = $"{source.Monitor.Width}x{source.Monitor.Height}";
        }
        catch (InvalidOperationException exception)
        {
            capture = exception.Message;
        }

        display.Restore(monitor);
        Thread.Sleep(1500);
        var after = ScreenPlatform.Current.Monitors()[0];
        var ok = applied && during.Width == other.Width && during.Height == other.Height && after.Width == monitor.Width && after.Height == monitor.Height;
        Console.WriteLine($"display:  to {Resolution.Text(other)} (auto would pick {(picked is { } size ? Resolution.Text(size) : "-")}): {(applied ? "switched" : "refused")}, "
            + $"then {during.Width}x{during.Height} (picture {capture}), back {after.Width}x{after.Height} ({(ok ? "ok" : "not as asked")})");
        return ok ? 0 : 1;
    }

    // A phone upright, turned and turned back, as a session does it; then the real monitor again. "--beside": without the mirroring. "--no-picture": without recording it (macOS asks the person at the Mac).
    public static int AnySizes(bool capture, bool beside)
    {
        var before = ScreenPlatform.Current.Monitors()[0];
        MacVirtualDisplay.Beside = beside;
        var count = ScreenPlatform.Current.Monitors().Count;
        var display = new MacDisplay();
        if (!display.TakesAnySize(before, 786, 1398))
        {
            Console.WriteLine("any size: this macOS makes no monitor");
            return 1;
        }

        var failed = 0;
        var source = capture ? new MacCapture(0) : null;
        var monitor = before;
        foreach (var (width, height) in new[] { (786, 1398), (1492, 700), (786, 1398), (1180, 1640) })
        {
            var clock = Stopwatch.StartNew();
            var applied = display.ApplyAnySize(monitor, width, height);
            var took = clock.ElapsedMilliseconds;
            monitor = ScreenPlatform.Current.Monitors()[0];
            var picture = "not asked for";
            var ok = applied && (monitor.Width, monitor.Height) == (width, height);
            if (capture)
            {
                source?.Dispose();
                source = null;
                try
                {
                    source = new MacCapture(0);
                    var pictures = 0;
                    var lit = false;
                    source.Next(1000, new PointerState(), (pixels, pitch) =>
                    {
                        pictures++;
                        lit = Lit(pixels, pitch, width, height);
                    });
                    picture = $"{source.Monitor.Width}x{source.Monitor.Height}{(lit ? "" : ", black")} after {clock.ElapsedMilliseconds} ms";
                    ok &= lit && (source.Monitor.Width, source.Monitor.Height) == (width, height);
                }
                catch (InvalidOperationException exception)
                {
                    picture = exception.Message;
                    ok = false;
                }
            }

            failed += ok ? 0 : 1;
            Console.WriteLine($"any size: {width}x{height} {(applied ? "made" : "refused")} in {took} ms, then {monitor.Width}x{monitor.Height}, picture {picture} ({(ok ? "ok" : "not as asked")})");
            Thread.Sleep(300);
        }

        source?.Dispose();
        display.Restore(monitor);
        var after = ScreenPlatform.Current.Monitors();
        var back = after.Count == count && (after[0].Width, after[0].Height) == (before.Width, before.Height);
        Console.WriteLine($"any size: back {after[0].Width}x{after[0].Height}, {after.Count} monitors ({(back ? "ok" : "not as before")})");
        return failed + (back ? 0 : 1);
    }

    private static unsafe bool Lit(nint pixels, int pitch, int width, int height)
    {
        for (var y = 0; y < height; y += 7)
        {
            var row = (byte*)pixels + (long)y * pitch;
            for (var x = 0; x < width * 4; x += 28)
            {
                if (row[x] + row[x + 1] + row[x + 2] > 30)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static int Audio()
    {
        var packets = 0;
        long bytes = 0;
        var loud = 0;
        try
        {
            var clock = Stopwatch.StartNew();
            using (new MacSound(opus: false, packet =>
            {
                Interlocked.Increment(ref packets);
                Interlocked.Add(ref bytes, packet.Length);
                for (var at = 0; at + 1 < packet.Length; at += 2)
                {
                    if (Math.Abs((short)(packet[at] | (packet[at + 1] << 8))) > 64)
                    {
                        Interlocked.Increment(ref loud);
                        break;
                    }
                }
            }))
            {
                Thread.Sleep(3000);
            }

            Console.WriteLine($"audio:    {packets} packets of 20 ms in {clock.ElapsedMilliseconds} ms, {bytes / 1024} KB, {loud} with sound in them");
            return packets > 0 ? 0 : 1;
        }
        catch (InvalidOperationException exception)
        {
            Console.WriteLine("audio:    " + exception.Message);
            return 1;
        }
    }
}
