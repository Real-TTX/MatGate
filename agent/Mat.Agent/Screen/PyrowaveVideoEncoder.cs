using Mat.Remote.Contracts.Desk;
using Matgate.Display.Video;

namespace Matgate.Agent.Screen;

// Step 15: the screen's pictures as PyroWave (Mat.Remote.Screen/Video/Pyrowave.cs) for the direct connection of a desk session in the local network. Every picture
// stands alone, so "keyFrame" changes nothing; a picture takes at most the bytes the bit rate leaves for it (DeskLanLimits.BitsPerSecond / frames a second), never
// more than DeskLanLimits.PyrowaveMaxPicture. The output goes out as "screen.video" with "picture": "pyrowave" - and only over the direct connection (ScreenPlugin).
internal sealed class PyrowaveVideoEncoder : IVideoEncoder
{
    private readonly PyrowaveEncoder _encoder;
    private readonly Action<byte[], bool> _output;
    private readonly int _budget;

    public PyrowaveVideoEncoder(int width, int height, int framesPerSecond, long bitsPerSecond, Action<byte[], bool> output)
    {
        if (!Pyrowave.Available)
        {
            throw new InvalidOperationException("PyroWave: " + Pyrowave.UnavailableReason);
        }

        _encoder = new PyrowaveEncoder(width, height);
        _output = output;
        _budget = Math.Min(Pyrowave.BytesPerPicture(width, height, bitsPerSecond, framesPerSecond), DeskLanLimits.PyrowaveMaxPicture);
    }

    public int Width => _encoder.Width;

    public int Height => _encoder.Height;

    public string Name => "PyroWave " + Pyrowave.LibraryVersion;

    public bool Encode(byte[] nv12, bool keyFrame)
    {
        _output(_encoder.Encode(nv12, _budget), true);
        return true;
    }

    public void Dispose() => _encoder.Dispose();
}
