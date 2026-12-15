using System.Diagnostics;
using Matgate.Display.Video;

namespace Matgate.Agent.Screen;

// screen-probe --pyrowave (step 15): whether PyroWave runs in this process - the library (in a single-file agent: unpacked from the bundle), Vulkan, the graphics card -
// and how long one 1080p picture takes through encoder and decoder. Prints a line; no picture of the desktop is involved.
internal static class PyrowaveProbe
{
    public static int Run()
    {
        if (Pyrowave.UnavailableReason is { } reason)
        {
            Console.WriteLine("pyrowave: no - " + reason);
            return 1;
        }

        const int width = 1920;
        const int height = 1080;
        var nv12 = new byte[width * height * 3 / 2];
        for (var index = 0; index < width * height; index++)
        {
            nv12[index] = (byte)(16 + index % 200);
        }

        Array.Fill(nv12, (byte)128, width * height, width * height / 2);
        using var encoder = new PyrowaveEncoder(width, height);
        using var decoder = new PyrowaveDecoder(width, height);
        var pixels = new byte[width * height * 4];
        var budget = Pyrowave.BytesPerPicture(width, height, 400_000_000, 60);
        // The first picture builds the shaders: not counted.
        decoder.Decode(encoder.Encode(nv12, budget), pixels);
        var clock = Stopwatch.StartNew();
        var picture = encoder.Encode(nv12, budget);
        var encoded = clock.Elapsed.TotalMilliseconds;
        clock.Restart();
        var decoded = decoder.Decode(picture, pixels);
        Console.WriteLine($"pyrowave: {Pyrowave.LibraryVersion}, 1080p picture {picture.Length / 1024} KB, encode {encoded:F1} ms, decode {(decoded ? $"{clock.Elapsed.TotalMilliseconds:F1} ms" : "failed")} (with the copies to and from the graphics card)");
        return decoded ? 0 : 1;
    }
}
