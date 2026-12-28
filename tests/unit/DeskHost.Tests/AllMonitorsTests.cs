using System.Text.Json.Nodes;
using Mat.Remote.Contracts.Desk;
using Matgate.Agent;
using Matgate.Agent.Overlay;
using Matgate.Agent.Screen;
using Xunit;

namespace Matgate.DeskHost.Tests;

// "Alle Bildschirme": where each monitor is in the picture and where a point of it is on the desktop, the pictures put together, sizes a video encoder takes, turned monitors.
public sealed unsafe class AllMonitorsTests
{
    private static MonitorInfo Monitor(int index, int left, int top, int width, int height) => new(index, "M" + index, left, top, width, height, index == 0);

    [Fact]
    public void The_picture_is_the_rectangle_around_all_monitors_also_left_of_and_above_the_primary()
    {
        var layout = AllMonitorsLayout.Of([Monitor(0, 0, 0, 1920, 1080), Monitor(1, -2560, -200, 2560, 1440), Monitor(2, 1920, 300, 1080, 1920)])!;

        Assert.Equal((-2560, -200, 5560, 2420), (layout.Picture.Left, layout.Picture.Top, layout.Picture.Width, layout.Picture.Height));
        Assert.Equal(ScreenFrames.AllMonitors, layout.Picture.Index);
        Assert.False(layout.Picture.Primary);
        Assert.Equal((2560, 200), layout.PlaceOf(layout.Monitors[0]));
        Assert.Equal((0, 0), layout.PlaceOf(layout.Monitors[1]));
        Assert.Equal((4480, 500), layout.PlaceOf(layout.Monitors[2]));
    }

    [Fact]
    public void Every_corner_of_every_monitor_is_itself_on_the_desktop()
    {
        var layout = AllMonitorsLayout.Of([Monitor(0, 0, 0, 1920, 1080), Monitor(1, -2560, -200, 2560, 1440), Monitor(2, 1920, 300, 1080, 1920)])!;
        foreach (var monitor in layout.Monitors)
        {
            var (left, top) = layout.PlaceOf(monitor);
            foreach (var (x, y) in new[] { (0, 0), (monitor.Width - 1, 0), (0, monitor.Height - 1), (monitor.Width - 1, monitor.Height - 1), (monitor.Width / 2, monitor.Height / 2) })
            {
                Assert.Equal((monitor.Left + x, monitor.Top + y), layout.ToDesktop(left + x, top + y));
            }
        }
    }

    [Fact]
    public void A_point_no_monitor_shows_is_taken_to_the_nearest_one()
    {
        var layout = AllMonitorsLayout.Of([Monitor(0, 0, 0, 1920, 1080), Monitor(1, 1920, 0, 800, 600)])!;

        Assert.Equal((2000, 599), layout.ToDesktop(2000, 610));
        Assert.Equal((1919, 1000), layout.ToDesktop(1925, 1000));
        Assert.Equal((2719, 599), layout.ToDesktop(5000, 700));
    }

    [Fact]
    public void One_monitor_or_a_cloned_one_is_not_several()
    {
        Assert.Null(AllMonitorsLayout.Of([Monitor(0, 0, 0, 1920, 1080)]));
        Assert.Null(AllMonitorsLayout.Of([Monitor(0, 0, 0, 1920, 1080), Monitor(1, 0, 0, 1920, 1080)]));
        Assert.False(AllMonitorsLayout.Offered([]));
        Assert.True(AllMonitorsLayout.Offered([Monitor(0, 0, 0, 1920, 1080), Monitor(1, 1920, 0, 1920, 1080)]));
    }

    [Fact]
    public void Monitors_placed_in_points_never_overlap_in_pixels()
    {
        // A Mac: a Retina display (2 pixels a point), one with 1 to its right (30 points lower), one with 1 to its left.
        var places = MonitorArrangement.InPixels([
            new(0, 0, 1440, 900, 2, 2880, 1800, true), new(1440, 30, 1920, 1080, 1, 1920, 1080, false), new(-1280, 0, 1280, 1024, 1, 1280, 1024, false)]);
        Assert.Equal([(0, 0), (2880, 30), (-1280, 0)], places);

        // The same scale everywhere: the points times it, whatever the arrangement (one above, a gap).
        var same = MonitorArrangement.InPixels([
            new(0, 0, 1000, 500, 2, 2000, 1000, true), new(-100, -400, 800, 400, 2, 1600, 800, false), new(1100, 50, 300, 300, 2, 600, 600, false)]);
        Assert.Equal([(0, 0), (-200, -800), (2200, 100)], same);
    }

    [Theory]
    [InlineData(3840, 1080, 3840, 1080)]
    [InlineData(5120, 1440, 4096, 1152)]
    [InlineData(7680, 2160, 4096, 1152)]
    [InlineData(5760, 1080, 4096, 768)]
    [InlineData(1080, 5760, 768, 4096)]
    [InlineData(3840, 4096, 2974, 3172)]
    public void A_picture_larger_than_H264_takes_is_made_smaller_by_what_is_needed(int width, int height, int fitWidth, int fitHeight)
    {
        var (w, h) = PictureSize.Fit(width, height, PictureSize.H264Side, PictureSize.H264Pixels);
        Assert.Equal((fitWidth, fitHeight), (w, h));
        Assert.True((long)w * h <= PictureSize.H264Pixels);
    }

    [Fact]
    public void Making_smaller_keeps_colours_and_places()
    {
        // Left half red, right half blue, 10 x 4 to 6 x 2.
        var source = Filled(10, 4, (x, _) => x < 5 ? 0xFFFF0000 : 0xFF0000FF);
        var target = new byte[6 * 2 * 4];
        fixed (byte* pixels = source)
        {
            PictureSize.Shrink(pixels, 40, 10, 4, target, 6, 2);
        }

        for (var y = 0; y < 2; y++)
        {
            for (var x = 0; x < 6; x++)
            {
                Assert.Equal(x < 3 ? 0xFFFF0000 : 0xFF0000FF, Pixel(target, 6, x, y));
            }
        }

        foreach (var (from, to) in new[] { (7680, 4096), (5000, 4096), (11520, 4096), (17, 16) })
        {
            var weights = PictureSize.Weights(from, to);
            Assert.All(weights, column => Assert.Equal(256, column.Weights.Sum()));
            Assert.All(weights, column => Assert.True(column.First >= 0 && column.First + column.Weights.Length <= from && column.Weights.All(weight => weight >= 0)));
        }
    }

    [Theory]
    [InlineData(90, 3, 2)]
    [InlineData(180, 2, 3)]
    [InlineData(270, 3, 2)]
    public void A_turned_monitor_is_turned_the_right_way(int degrees, int width, int height)
    {
        // The panel's picture, 2 or 3 pixels wide: each pixel says where it is (x + 16 y).
        var (panelWidth, panelHeight) = degrees == 180 ? (width, height) : (height, width);
        var source = Filled(panelWidth, panelHeight, (x, y) => (uint)(x + (16 * y)));
        var target = new byte[width * height * 4];
        fixed (byte* pixels = source)
        {
            PictureTurn.Turn(pixels, panelWidth * 4, degrees, target, width, height);
        }

        // Clockwise: the panel's top left corner goes to the top right, the bottom right, the bottom left.
        var (cornerX, cornerY) = degrees switch { 90 => (width - 1, 0), 180 => (width - 1, height - 1), _ => (0, height - 1) };
        Assert.Equal(0u, Pixel(target, width, cornerX, cornerY));
        // And the pixel right of it goes down, to the left, up.
        var (nextX, nextY) = degrees switch { 90 => (cornerX, 1), 180 => (cornerX - 1, cornerY), _ => (0, cornerY - 1) };
        Assert.Equal(1u, Pixel(target, width, nextX, nextY));
    }

    [Fact]
    public void The_pictures_are_put_together_and_the_pointer_follows_from_one_monitor_to_the_other()
    {
        var left = new FakeSource(Monitor(1, -4, 0, 4, 2), 0xFF112233);
        var main = new FakeSource(Monitor(0, 0, 0, 2, 4), 0xFF445566);
        using var all = new AllMonitorsSource(AllMonitorsLayout.Of([main.Monitor, left.Monitor])!, index => index == 0 ? main : left, _ => true);
        var pointer = new PointerState();
        byte[] picture = [];
        void Take(nint pixels, int pitch)
        {
            Assert.Equal(6 * 4, pitch);
            picture = new ReadOnlySpan<byte>((void*)pixels, pitch * 4).ToArray();
        }

        main.PointerAt(1, 3);
        left.PointerGone();
        Assert.Equal(Grab.Image, all.Next(100, pointer, Take));
        Assert.Equal(0xFF112233, Pixel(picture, 6, 0, 0));
        Assert.Equal(0xFF445566, Pixel(picture, 6, 4, 0));
        Assert.Equal(0xFF445566, Pixel(picture, 6, 5, 3));
        // Below the smaller monitor there is nothing: black.
        Assert.Equal(0u, Pixel(picture, 6, 0, 3));
        Assert.Equal((5, 3, true, true), (pointer.X, pointer.Y, pointer.Visible, pointer.Moved));

        // Over to the left one, whose word comes first: the one it left must not hide it.
        pointer.Moved = false;
        left.PointerAt(3, 1);
        main.PointerGone();
        Assert.Equal(Grab.PointerOnly, all.Next(100, pointer, Take));
        Assert.Equal((3, 1, true), (pointer.X, pointer.Y, pointer.Visible));

        pointer.Moved = false;
        Assert.Equal(Grab.Nothing, all.Next(20, pointer, Take));

        left.Lost = true;
        Assert.Equal(Grab.Lost, all.Next(20, pointer, Take));
    }

    [Fact]
    public void A_monitor_that_cannot_be_captured_stays_black_and_none_at_all_is_an_error()
    {
        var main = new FakeSource(Monitor(0, 0, 0, 2, 2), 0xFF445566);
        var layout = AllMonitorsLayout.Of([main.Monitor, Monitor(1, 2, 0, 2, 2)])!;
        using var all = new AllMonitorsSource(layout, index => index == 0 ? main : throw new InvalidOperationException("asleep"), exception => exception is InvalidOperationException);
        byte[] picture = [];
        Assert.Equal(Grab.Image, all.Next(100, new PointerState(), (pixels, pitch) => picture = new ReadOnlySpan<byte>((void*)pixels, pitch * 2).ToArray()));
        Assert.Equal(0xFF445566, Pixel(picture, 4, 1, 1));
        Assert.Equal(0u, Pixel(picture, 4, 2, 0));

        Assert.Throws<InvalidOperationException>(() => new AllMonitorsSource(layout, _ => throw new InvalidOperationException("asleep"), exception => exception is InvalidOperationException));
    }

    [Fact]
    public void A_tile_too_large_for_one_message_goes_out_in_strips()
    {
        var random = new Random(5);
        var picture = new byte[64 * 64 * 4];
        random.NextBytes(picture);
        var tile = new TileEncoder(64, 64).Next(picture, key: true)!;
        var pieces = TileEncoder.Pieces(tile, picture, 64 * 4, 4000).ToList();

        Assert.True(pieces.Count > 1);
        Assert.All(pieces, piece => Assert.True(piece.Packed.Length <= 4000));
        Assert.Equal(64, pieces.Sum(piece => piece.Height));
        var rows = pieces.SelectMany(piece => ScreenTiles.Unpack(piece.Packed, piece.Width, piece.Height)).ToArray();
        Assert.Equal(picture, rows);
    }

    [Fact]
    public void Changes_on_two_monitors_are_two_small_tiles()
    {
        var sent = new List<TileFrame>();
        using var encoder = new TileVideoEncoder(100, 10, (tile, _, _) => sent.Add(tile), [(0, 0, 50, 10), (50, 0, 50, 10)]);
        var picture = new byte[100 * 10 * 4];
        encoder.Encode(picture, keyFrame: true);
        Assert.True(Assert.Single(sent).Whole);

        sent.Clear();
        picture[((2 * 100) + 3) * 4] = 200;
        picture[((7 * 100) + 90) * 4] = 200;
        encoder.Encode(picture, keyFrame: false);
        Assert.Equal([(3, 2, 1, 1), (90, 7, 1, 1)], sent.Select(tile => (tile.X, tile.Y, tile.Width, tile.Height)));

        sent.Clear();
        encoder.Encode(picture, keyFrame: false);
        Assert.Empty(sent);
    }

    [Fact]
    public void The_notice_is_on_the_primary_monitor_while_all_are_seen()
    {
        var wide = new OverlayScreen(new OverlayRect(-3840, 0, 3840, 2160), 1.5, false);
        var primary = new OverlayScreen(new OverlayRect(0, 0, 1920, 1080), 1, true);

        Assert.Same(primary, OverlayLayout.Shown([wide, primary], new OverlayRect(-3840, 0, 5760, 2160)));
        Assert.Same(wide, OverlayLayout.Shown([wide, primary], new OverlayRect(-3840, 0, 3840, 2160)));
    }

    private static byte[] Filled(int width, int height, Func<int, int, uint> colour)
    {
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                BitConverter.TryWriteBytes(pixels.AsSpan(((y * width) + x) * 4), colour(x, y));
            }
        }

        return pixels;
    }

    private static uint Pixel(byte[] picture, int width, int x, int y) => BitConverter.ToUInt32(picture, ((y * width) + x) * 4);

    // A monitor of one colour that shows one picture and then stands still.
    private sealed class FakeSource(MonitorInfo monitor, uint colour) : IScreenSource
    {
        private bool _shown;
        private (int X, int Y, bool Visible)? _pointer;

        public bool Lost { get; set; }

        public MonitorInfo Monitor { get; } = monitor;

        public void PointerAt(int x, int y) => _pointer = (x, y, true);

        public void PointerGone() => _pointer = (0, 0, false);

        public Grab Next(int timeout, PointerState pointer, Action<nint, int> image)
        {
            if (Lost)
            {
                return Grab.Lost;
            }

            var moved = _pointer is not null;
            if (_pointer is { } place)
            {
                (pointer.X, pointer.Y, pointer.Visible, pointer.Moved) = (place.X, place.Y, place.Visible, true);
                _pointer = null;
            }

            if (_shown)
            {
                return moved ? Grab.PointerOnly : Grab.Nothing;
            }

            _shown = true;
            fixed (byte* pixels = Filled(Monitor.Width, Monitor.Height, (_, _) => colour))
            {
                image((nint)pixels, Monitor.Width * 4);
            }

            return Grab.Image;
        }

        public void Dispose()
        {
        }
    }
}

// The same through a whole session of the agent's screen in test mode (TEST1 1280 x 720, TEST2 800 x 600 to its right).
[Collection("test display")]
public sealed class AllMonitorsSessionTests
{
    private static AgentFrame Evt(string session, string op, JsonObject data)
    {
        data["session"] = session;
        return new AgentFrame { Kind = "evt", Op = op, Data = data };
    }

    private static async Task<AgentFrame> OpenAsync(ScreenPlugin screen, FrameLog log, string session, int? monitor)
    {
        var data = new JsonObject { ["session"] = session, ["picture"] = "tiles" };
        if (monitor is { } index)
        {
            data["monitor"] = index;
        }

        return await screen.OpenAsync(new AgentFrame { Id = 1, Kind = "req", Op = "screen.open", Data = data }, log.SendAsync);
    }

    private static async Task MovedToAsync(ScreenPlugin screen, FrameLog log, string session, int x, int y, int w, int h, string wanted)
    {
        screen.Event(Evt(session, "screen.input", new JsonObject { ["t"] = "m", ["x"] = x, ["y"] = y, ["w"] = w, ["h"] = h }));
        var deadline = DateTime.UtcNow + FrameLog.Wait;
        var seen = new List<string>();
        while (DateTime.UtcNow < deadline)
        {
            var text = (await log.NextAsync("screen.debug")).Text("text") ?? "";
            seen.Add(text);
            if (text == wanted)
            {
                return;
            }
        }

        Assert.Fail($"No '{wanted}', only: {string.Join(" | ", seen)}");
    }

    [Fact]
    public async Task All_monitors_are_one_picture_and_the_mouse_reaches_each()
    {
        const string session = "all-monitors-session-1";
        var screen = new ScreenPlugin(new AgentCoreConfig());
        var log = new FrameLog();
        try
        {
            var opened = await OpenAsync(screen, log, session, ScreenFrames.AllMonitors);
            Assert.Equal(ScreenFrames.AllMonitors, opened.Int("monitor"));
            Assert.True(opened.Bool(ScreenFrames.AllMonitorsOffered));
            Assert.Equal((2080, 720), (opened.Int("width"), opened.Int("height")));

            var monitor = await log.NextAsync("screen.monitor");
            Assert.Equal(ScreenFrames.AllMonitors, monitor.Int("monitor"));
            Assert.True(monitor.Bool(ScreenFrames.AllMonitorsOffered));
            Assert.Equal((2080, 720), (monitor.Int("width"), monitor.Int("height")));
            Assert.Equal((0, 0), (monitor.Int("monitorLeft", -9), monitor.Int("monitorTop", -9)));
            Assert.Empty(monitor.Data!["modes"]!.AsArray());
            Assert.Equal(2, monitor.Data["monitors"]!.AsArray().Count);
            Assert.Equal((0, 0, 2080, 720), (screen.ViewedMonitor!.Value.Left, screen.ViewedMonitor.Value.Top, screen.ViewedMonitor.Value.Width, screen.ViewedMonitor.Value.Height));

            var tile = await log.NextAsync(ScreenTiles.Op);
            Assert.Equal((2080, 720), (tile.Int("width"), tile.Int("height")));

            await MovedToAsync(screen, log, session, 640, 360, 2080, 720, "move 640,360");
            await MovedToAsync(screen, log, session, 1680, 300, 2080, 720, "move 1680,300");
            // Computed for a picture half as large.
            await MovedToAsync(screen, log, session, 840, 150, 1040, 360, "move 1680,300");
            // Below the smaller monitor: its last row.
            await MovedToAsync(screen, log, session, 1700, 700, 2080, 720, "move 1700,599");

            // A resolution asked for meanwhile changes no monitor.
            screen.Event(Evt(session, "screen.config", new JsonObject { ["resolution"] = "1024x768", [ScreenFrames.FitUser] = true }));
            await log.NextAsync("screen.monitor");
            Assert.Equal((1280, 720), TestDisplay.Size(0));

            // One monitor, and back.
            screen.Event(Evt(session, "screen.config", new JsonObject { ["resolution"] = "native", ["monitor"] = 1 }));
            await log.WaitFor(() => screen.ViewedMonitor is { Name: "TEST2" }, "the second monitor");
            await MovedToAsync(screen, log, session, 10, 10, 800, 600, "move 1290,10");
            screen.Event(Evt(session, "screen.config", new JsonObject { ["monitor"] = ScreenFrames.AllMonitors }));
            await log.WaitFor(() => screen.ViewedMonitor is { Width: 2080 }, "all monitors again");
        }
        finally
        {
            screen.Event(Evt(session, "screen.close", new JsonObject()));
        }
    }

    [Fact]
    public async Task One_window_is_shown_alone_and_all_monitors_come_back_after_it()
    {
        const string session = "all-monitors-session-2";
        TestWindowList.Extra[9002] = ("On the second", new WindowBounds(1400, 100, 400, 300));
        var screen = new ScreenPlugin(new AgentCoreConfig());
        var log = new FrameLog();
        try
        {
            await OpenAsync(screen, log, session, ScreenFrames.AllMonitors);
            screen.Event(Evt(session, "screen.window", new JsonObject { ["id"] = "9002", ["only"] = true }));
            await log.WaitFor(() => screen.ViewedMonitor is { Name: "TEST2" }, "the window's monitor");
            screen.Event(Evt(session, "screen.window", new JsonObject { ["id"] = "0" }));
            await log.WaitFor(() => screen.ViewedMonitor is { Width: 2080 }, "all monitors again");
        }
        finally
        {
            screen.Event(Evt(session, "screen.close", new JsonObject()));
            TestWindowList.Extra.TryRemove(9002, out _);
        }
    }

    [Fact]
    public async Task Another_resolution_of_one_monitor_lays_the_picture_out_again()
    {
        const string session = "all-monitors-session-3";
        var screen = new ScreenPlugin(new AgentCoreConfig());
        var log = new FrameLog();
        var display = new TestDisplay(_ => { });
        var second = TestPattern.Monitors()[1];
        try
        {
            await OpenAsync(screen, log, session, ScreenFrames.AllMonitors);
            await log.WaitFor(() => screen.ViewedMonitor is { Width: 2080 }, "all monitors");
            display.Apply(second, 1024, 768);
            await log.WaitFor(() => screen.ViewedMonitor is { Width: 1280 + 1024, Height: 768 }, "the new picture");
        }
        finally
        {
            screen.Event(Evt(session, "screen.close", new JsonObject()));
            display.Restore(second);
        }
    }

    [Fact]
    public async Task Monitors_wider_together_than_a_video_arrive_smaller_and_the_mouse_still_fits()
    {
        const string session = "all-monitors-session-5";
        var screen = new ScreenPlugin(new AgentCoreConfig());
        var log = new FrameLog();
        var display = new TestDisplay(_ => { });
        var second = TestPattern.Monitors()[1];
        try
        {
            display.Apply(second, 3840, 2160);
            await screen.OpenAsync(new AgentFrame { Id = 1, Kind = "req", Op = "screen.open", Data = new JsonObject { ["session"] = session, ["picture"] = "h264", ["maxWidth"] = 1920, ["monitor"] = ScreenFrames.AllMonitors } }, log.SendAsync);
            AgentFrame monitor;
            do
            {
                monitor = await log.NextAsync("screen.monitor");
            }
            while (monitor.Int("videoWidth") == 0);

            Assert.Equal((5120, 2160), (monitor.Int("width"), monitor.Int("height")));
            if (monitor.Text("picture") == "tiles")
            {
                // This computer has no H.264 encoder that takes it: tiles, as with a single monitor.
                var tile = await log.NextAsync(ScreenTiles.Op);
                Assert.Equal((5120, 2160), (tile.Int("screenWidth"), tile.Int("screenHeight")));
            }
            else
            {
                Assert.Equal((4096, 1728), (monitor.Int("videoWidth"), monitor.Int("videoHeight")));
                var video = await log.NextAsync("screen.video");
                Assert.Equal((4096, 1728), (video.Int("width"), video.Int("height")));
                Assert.True(video.Payload.Length > 0);
            }

            await MovedToAsync(screen, log, session, 2048, 864, 4096, 1728, "move 2560,1080");
        }
        finally
        {
            screen.Event(Evt(session, "screen.close", new JsonObject()));
            display.Restore(second);
        }
    }

    [Fact]
    public async Task A_viewer_that_never_asks_still_gets_the_primary_monitor()
    {
        const string session = "all-monitors-session-4";
        var screen = new ScreenPlugin(new AgentCoreConfig());
        var log = new FrameLog();
        try
        {
            Assert.Equal(0, (await OpenAsync(screen, log, session, null)).Int("monitor", -9));
            screen.Event(Evt(session, "screen.config", new JsonObject { ["monitor"] = -1 }));
            Assert.Equal(0, (await log.NextAsync("screen.monitor")).Int("monitor", -9));
        }
        finally
        {
            screen.Event(Evt(session, "screen.close", new JsonObject()));
        }
    }
}
