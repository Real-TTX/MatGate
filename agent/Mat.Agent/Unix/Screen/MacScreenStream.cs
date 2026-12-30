using Matgate.Agent.Screen;

namespace Matgate.Agent.Unix.Screen;

// The picture of one display as one stream that goes on (ScreenCaptureKit). From macOS 15 on the Mac asks the person at it when a program records without the system's own
// picker - with CGDisplayCreateImage at EVERY picture, dozens of windows on top of each other until somebody answered; a stream is asked about once, when it starts. So one is
// kept as long as it can be: another resolution changes it instead of starting a new one, and it outlives its last user for a few seconds.
internal sealed unsafe class MacScreenStream : MacScreenKit.Receiver
{
    private const uint Bgra = 0x42475241;
    private static readonly TimeSpan Linger = TimeSpan.FromSeconds(4);
    private static readonly object Gate = new();
    private static readonly Dictionary<uint, MacScreenStream> Running = [];
    private static readonly RestartPause Pause = new();

    private uint _display;
    private readonly object _frameGate = new();
    private readonly long _startedAt = Environment.TickCount64;
    private nint _stream;
    private nint _output;
    private nint _queue;
    private nint _frame;
    private long _number;
    private int _users;
    private int _leases;
    private (int Width, int Height) _size;
    private string? _stopped;
    private bool _closed;

    private MacScreenStream(uint display) => _display = display;

    // The stream of this display in this size, running. Give it back with Release.
    public static MacScreenStream Open(uint display, int width, int height)
    {
        lock (Gate)
        {
            var pool = Mac.objc_autoreleasePoolPush();
            try
            {
                if (Running.TryGetValue(display, out var stream) && stream._stopped is null)
                {
                    stream.Resize(width, height);
                }
                else
                {
                    stream?.Close();
                    if (Pause.Left(Environment.TickCount64) is > 0 and var left)
                    {
                        throw new InvalidOperationException($"macOS ended the recording of the screen; the next try is in {(left + 999) / 1000} s.");
                    }

                    stream = new MacScreenStream(display);
                    try
                    {
                        stream.Start(width, height);
                    }
                    catch
                    {
                        Pause.Ended(0, Environment.TickCount64);
                        stream.Close();
                        throw;
                    }

                    Running[display] = stream;
                }

                stream._users++;
                stream._leases++;
                return stream;
            }
            finally
            {
                Mac.objc_autoreleasePoolPop(pool);
            }
        }
    }

    // Another display takes this one's place (MacVirtualDisplay): the stream goes on with that one's picture instead of a new one that macOS would ask about again.
    public static void Move(uint from, uint to)
    {
        lock (Gate)
        {
            if (!Running.TryGetValue(from, out var stream))
            {
                return;
            }

            var pool = Mac.objc_autoreleasePoolPush();
            try
            {
                var filter = MacScreenKit.Filter(to, wait: true);
                try
                {
                    MacScreenKit.Ask("updateContentFilter:completionHandler:", stream._stream, withContent: false, TimeSpan.FromSeconds(5), filter);
                }
                finally
                {
                    Mac.Call(filter, "release");
                }

                Running.Remove(from);
                stream._display = to;
                // Asked for its size again: the picture in it is the other display's.
                stream._size = default;
                Running[to] = stream;
            }
            catch (Exception exception) when (exception is InvalidOperationException or MacScreenKit.NoAnswerException)
            {
                AgentLog.Write("Screen: the recording could not go on with the other display, a new one is started - " + exception.Message);
                stream.Close();
            }
            finally
            {
                Mac.objc_autoreleasePoolPop(pool);
            }
        }
    }

    public void Release()
    {
        lock (Gate)
        {
            var lease = _leases;
            if (--_users > 0)
            {
                return;
            }

            // Another one may want it at once: the resolution changed, or the viewer came back.
            _ = Task.Delay(Linger).ContinueWith(_ =>
            {
                lock (Gate)
                {
                    if (_users == 0 && _leases == lease)
                    {
                        Close();
                    }
                }
            }, TaskScheduler.Default);
        }
    }

    // Waits up to `timeout` for a picture after number `seen` and lends it: address, bytes in a row, width, height. False when none came.
    public bool Take(ref long seen, int timeout, Action<nint, int, int, int> use)
    {
        nint frame;
        lock (_frameGate)
        {
            if (_number == seen && _stopped is null && timeout > 0)
            {
                Monitor.Wait(_frameGate, timeout);
            }

            if (_stopped is { } why)
            {
                throw new InvalidOperationException("macOS ended the recording of the screen: " + why);
            }

            if (_number == seen || _frame == 0)
            {
                return false;
            }

            seen = _number;
            frame = Mac.CFRetain(_frame);
        }

        try
        {
            if (Mac.CVPixelBufferLockBaseAddress(frame, 1) != 0)
            {
                return false;
            }

            try
            {
                use(Mac.CVPixelBufferGetBaseAddress(frame), (int)Mac.CVPixelBufferGetBytesPerRow(frame), (int)Mac.CVPixelBufferGetWidth(frame), (int)Mac.CVPixelBufferGetHeight(frame));
                return true;
            }
            finally
            {
                Mac.CVPixelBufferUnlockBaseAddress(frame, 1);
            }
        }
        finally
        {
            Mac.CFRelease(frame);
        }
    }

    private void Start(int width, int height)
    {
        var filter = MacScreenKit.Filter(_display);
        var configuration = Configuration(width, height);
        try
        {
            _output = MacScreenKit.Output(this);
            _stream = Mac.Send(Mac.Call(Mac.objc_getClass("SCStream"), "alloc"), Mac.sel_registerName("initWithFilter:configuration:delegate:"), filter, configuration, _output);
        }
        finally
        {
            Mac.Call(filter, "release");
            Mac.Call(configuration, "release");
        }

        if (_stream == 0)
        {
            throw new InvalidOperationException("ScreenCaptureKit made no stream of the display.");
        }

        _queue = Mac.dispatch_queue_create("Matgate screen", 0);
        nint error = 0;
        if (!Mac.Yes(Mac.Send(_stream, Mac.sel_registerName("addStreamOutput:type:sampleHandlerQueue:error:"), _output, MacScreenKit.ScreenOutput, _queue, (nint)(&error))))
        {
            throw new InvalidOperationException("ScreenCaptureKit takes no picture from this stream: " + Mac.ErrorText(error));
        }

        try
        {
            MacScreenKit.Ask("startCaptureWithCompletionHandler:", _stream, withContent: false, TimeSpan.FromSeconds(12));
        }
        catch (MacScreenKit.NoAnswerException)
        {
            throw new InvalidOperationException("The Mac asks whether its screen may be recorded: click Allow there, then connect again.");
        }

        _size = (width, height);
    }

    private void Resize(int width, int height)
    {
        if (_size == (width, height))
        {
            return;
        }

        var configuration = Configuration(width, height);
        try
        {
            MacScreenKit.Ask("updateConfiguration:completionHandler:", _stream, withContent: false, TimeSpan.FromSeconds(5), configuration);
            _size = (width, height);
        }
        finally
        {
            Mac.Call(configuration, "release");
        }
    }

    private static nint Configuration(int width, int height)
    {
        var configuration = Mac.New("SCStreamConfiguration");
        Mac.Call(configuration, "setWidth:", width);
        Mac.Call(configuration, "setHeight:", height);
        Mac.Call(configuration, "setPixelFormat:", (nint)Bgra);
        // The pointer travels on its own (PointerState).
        Mac.Call(configuration, "setShowsCursor:", 0);
        Mac.Call(configuration, "setQueueDepth:", 5);
        Mac.Send(configuration, Mac.sel_registerName("setMinimumFrameInterval:"), new CMTime { Value = 1, Timescale = 60, Flags = 1 });
        return configuration;
    }

    // One sample: a new picture, or only word that nothing changed (no picture in it).
    public void Take(nint sample, int type)
    {
        var picture = type == MacScreenKit.ScreenOutput ? Mac.CMSampleBufferGetImageBuffer(sample) : 0;
        if (picture == 0)
        {
            return;
        }

        lock (_frameGate)
        {
            if (_closed)
            {
                return;
            }

            if (_frame != 0)
            {
                Mac.CFRelease(_frame);
            }

            _frame = Mac.CFRetain(picture);
            _number++;
            Monitor.PulseAll(_frameGate);
        }
    }

    public void Stopped(string why)
    {
        lock (_frameGate)
        {
            if (_closed || _stopped is not null)
            {
                return;
            }

            _stopped = why;
            Monitor.PulseAll(_frameGate);
        }

        AgentLog.Write("Screen: macOS ended the recording: " + why);
        var now = Environment.TickCount64;
        Pause.Ended(now - _startedAt, now);
    }

    private void Close()
    {
        lock (_frameGate)
        {
            if (_closed)
            {
                return;
            }

            _closed = true;
            _stopped ??= "closed";
            if (_frame != 0)
            {
                Mac.CFRelease(_frame);
                _frame = 0;
            }

            Monitor.PulseAll(_frameGate);
        }

        if (Running.TryGetValue(_display, out var mine) && ReferenceEquals(mine, this))
        {
            Running.Remove(_display);
        }

        var pool = Mac.objc_autoreleasePoolPush();
        try
        {
            if (_stream != 0)
            {
                Mac.Call(_stream, "stopCaptureWithCompletionHandler:", 0);
                Mac.Send(_stream, Mac.sel_registerName("removeStreamOutput:type:error:"), _output, MacScreenKit.ScreenOutput, 0);
                Mac.Call(_stream, "release");
                _stream = 0;
            }

            if (_output != 0)
            {
                MacScreenKit.Forget(_output);
                _output = 0;
            }

            if (_queue != 0)
            {
                Mac.dispatch_release(_queue);
                _queue = 0;
            }
        }
        finally
        {
            Mac.objc_autoreleasePoolPop(pool);
        }
    }
}
