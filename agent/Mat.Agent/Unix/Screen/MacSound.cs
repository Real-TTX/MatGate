using Matgate.Agent.Screen;

namespace Matgate.Agent.Unix.Screen;

// What the Mac plays, from ScreenCaptureKit (macOS 13 and later): a stream of the main display that carries
// the sound of every program - its picture is set as small and rare as macOS allows, the screen itself comes
// from MacCapture. It needs the permission the screen needs ("Screen & System Audio Recording"), nothing more.
internal sealed unsafe class MacSound : MacScreenKit.Receiver, IDisposable
{
    private readonly AudioPackets _packets;
    private readonly object _gate = new();
    private nint _stream;
    private nint _output;
    private nint _queue;
    private volatile bool _disposed;

    public MacSound(bool opus, Action<byte[]> send)
    {
        if (!MacScreenKit.IsAvailable)
        {
            throw new InvalidOperationException("This Mac has no ScreenCaptureKit - its sound needs macOS 13 or later.");
        }

        if (Mac.CGPreflightScreenCaptureAccess() == 0)
        {
            throw new InvalidOperationException("macOS does not let the agent record the screen and its sound: allow it under System Settings > Privacy & Security > Screen & System Audio Recording.");
        }

        _packets = new AudioPackets(opus, send);
        var pool = Mac.objc_autoreleasePoolPush();
        try
        {
            Open();
        }
        catch
        {
            Dispose();
            throw;
        }
        finally
        {
            Mac.objc_autoreleasePoolPop(pool);
        }
    }

    private void Open()
    {
        var filter = MacScreenKit.Filter(Mac.CGMainDisplayID());
        var configuration = Mac.New("SCStreamConfiguration");
        try
        {
            Mac.Call(configuration, "setCapturesAudio:", 1);
            Mac.Call(configuration, "setSampleRate:", ScreenPlatform.AudioSampleRate);
            Mac.Call(configuration, "setChannelCount:", 2);
            Mac.Call(configuration, "setExcludesCurrentProcessAudio:", 1);
            // The picture of this stream goes nowhere: as small and as rare as it can be.
            Mac.Call(configuration, "setWidth:", 64);
            Mac.Call(configuration, "setHeight:", 64);
            Mac.Send(configuration, Mac.sel_registerName("setMinimumFrameInterval:"), new CMTime { Value = 1, Timescale = 1, Flags = 1 });
            _stream = Mac.Send(Mac.Call(Mac.objc_getClass("SCStream"), "alloc"), Mac.sel_registerName("initWithFilter:configuration:delegate:"), filter, configuration, 0);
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

        _output = MacScreenKit.Output(this);
        _queue = Mac.dispatch_queue_create("Matgate sound", 0);
        nint error = 0;
        if (!Mac.Yes(Mac.Send(_stream, Mac.sel_registerName("addStreamOutput:type:sampleHandlerQueue:error:"), _output, MacScreenKit.AudioOutput, _queue, (nint)(&error))))
        {
            throw new InvalidOperationException("ScreenCaptureKit takes no sound from this stream: " + Mac.ErrorText(error));
        }

        MacScreenKit.Ask("startCaptureWithCompletionHandler:", _stream, withContent: false, TimeSpan.FromSeconds(10));
    }

    void MacScreenKit.Receiver.Take(nint sample, int type)
    {
        if (type == MacScreenKit.AudioOutput && !_disposed)
        {
            Take(sample);
        }
    }

    void MacScreenKit.Receiver.Stopped(string why) => AgentLog.Write("Screen sound: macOS ended it: " + why);

    // One buffer of sound: float or 16-bit samples, the channels side by side or one buffer each.
    private void Take(nint sample)
    {
        var format = Mac.CMAudioFormatDescriptionGetStreamBasicDescription(Mac.CMSampleBufferGetFormatDescription(sample));
        var frames = (int)Mac.CMSampleBufferGetNumSamples(sample);
        if (format is null || frames <= 0 || format->ChannelsPerFrame == 0)
        {
            return;
        }

        var isFloat = (format->FormatFlags & 1) != 0;
        var separate = (format->FormatFlags & 0x20) != 0;
        var bits = (int)format->BitsPerChannel;
        var channels = (int)format->ChannelsPerFrame;
        var rate = (int)Math.Round(format->SampleRate);
        if (!(isFloat && bits == 32) && bits != 16)
        {
            return;
        }

        var list = stackalloc byte[512];
        if (Mac.CMSampleBufferGetAudioBufferListWithRetainedBlockBuffer(sample, out _, list, 512, 0, 0, 1, out var block) != 0)
        {
            return;
        }

        try
        {
            // Where the left and the right channel are: two buffers, or one with every second sample.
            var count = (int)Math.Min(*(uint*)list, 30);
            var buffers = (AudioBuffer*)(list + 8);
            if (count == 0 || buffers[0].Data == 0)
            {
                return;
            }

            var bytes = bits / 8;
            var second = separate && channels > 1 && count > 1 && buffers[1].Data != 0;
            var leftData = buffers[0].Data;
            var rightData = second ? buffers[1].Data : buffers[0].Data;
            var leftSize = (int)buffers[0].ByteSize / bytes;
            var rightSize = second ? (int)buffers[1].ByteSize / bytes : leftSize;
            var step = separate ? 1 : channels;
            var rightOffset = separate ? 0 : channels > 1 ? 1 : 0;
            lock (_gate)
            {
                for (var frame = 0; frame < frames; frame++)
                {
                    var leftAt = frame * step;
                    var rightAt = frame * step + rightOffset;
                    if (leftAt >= leftSize || rightAt >= rightSize)
                    {
                        break;
                    }

                    var left = isFloat ? ((float*)leftData)[leftAt] : ((short*)leftData)[leftAt] / 32768f;
                    var right = isFloat ? ((float*)rightData)[rightAt] : ((short*)rightData)[rightAt] / 32768f;
                    _packets.Add(left, right, rate);
                }
            }
        }
        finally
        {
            if (block != 0)
            {
                Mac.CFRelease(block);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        var pool = Mac.objc_autoreleasePoolPush();
        try
        {
            if (_stream != 0)
            {
                Mac.Call(_stream, "stopCaptureWithCompletionHandler:", 0);
                if (_output != 0)
                {
                    Mac.Send(_stream, Mac.sel_registerName("removeStreamOutput:type:error:"), _output, MacScreenKit.AudioOutput, 0);
                }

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
