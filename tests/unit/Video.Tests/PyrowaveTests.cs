using System.Buffers.Binary;
using Xunit;

namespace Matgate.Display.Video.Tests;

// PyroWave (Pyrowave.cs) end to end: an NV12 picture through the encoder, the wire form, the decoder and I420Convert. Needs the
// library (next to the tests, or MATGATE_PYROWAVE_LIBRARY) and a Vulkan device - a graphics card, or lavapipe in CI
// (.github/workflows/pyrowave-native.yml). Without them the tests are skipped, except the ones that need neither.
public sealed class PyrowaveTests
{
    private const int Width = 1280;
    private const int Height = 720;

    [Fact]
    public void OddSizesAreRefusedBeforeTheLibraryIsAsked()
    {
        Assert.Throws<ArgumentException>(() => new PyrowaveEncoder(1279, 720));
        Assert.Throws<ArgumentException>(() => new PyrowaveDecoder(1280, 0));
    }

    [Fact]
    public void BudgetStaysWithinWhatTheCodecHandles()
    {
        // 300 Mbit/s at 60 pictures a second on 1080p: 625 000 bytes, within the limits.
        Assert.Equal(625_000, Pyrowave.BytesPerPicture(1920, 1080, 300_000_000, 60));
        // A tiny rate cannot starve a picture, a huge one cannot waste more than a byte a pixel.
        Assert.Equal(1920 * 1080 / 16, Pyrowave.BytesPerPicture(1920, 1080, 1_000_000, 60));
        Assert.Equal(1920 * 1080, Pyrowave.BytesPerPicture(1920, 1080, 10_000_000_000, 60));
    }

    [Fact]
    public void APictureComesBackCloseToTheOriginal()
    {
        Assert.SkipUnless(Pyrowave.Available, "PyroWave: " + Pyrowave.UnavailableReason);

        var nv12 = Picture(Width, Height);
        using var encoder = new PyrowaveEncoder(Width, Height);
        using var decoder = new PyrowaveDecoder(Width, Height);

        var budget = Pyrowave.BytesPerPicture(Width, Height, 300_000_000, 60);
        var wire = encoder.Encode(nv12, budget);
        Assert.InRange(wire.Length, 1000, budget + 64 * 1024);

        var decoded = new byte[Width * Height * 4];
        Assert.True(decoder.Decode(wire, decoded));

        var expected = Reference(nv12, Width, Height);
        var psnr = Psnr(expected, decoded);
        Report.Line($"PyroWave {Pyrowave.LibraryVersion}: {Width}x{Height}, {wire.Length} bytes, PSNR {psnr:F1} dB");
        Assert.True(psnr > 38, $"PSNR {psnr:F1} dB");
    }

    [Fact]
    public void ManyPicturesInARowAndASmallBudget()
    {
        Assert.SkipUnless(Pyrowave.Available, "PyroWave: " + Pyrowave.UnavailableReason);

        using var encoder = new PyrowaveEncoder(Width, Height);
        using var decoder = new PyrowaveDecoder(Width, Height);
        var decoded = new byte[Width * Height * 4];
        var budget = Pyrowave.BytesPerPicture(Width, Height, 30_000_000, 60);
        for (var frame = 0; frame < 30; frame++)
        {
            var wire = encoder.Encode(Picture(Width, Height, frame * 7), budget);
            Assert.InRange(wire.Length, 1, budget + 16 * 1024);
            Assert.True(decoder.Decode(wire, decoded), $"picture {frame}");
        }
    }

    [Fact]
    public void DamagedPicturesAreRefusedAndTheNextOneDecodes()
    {
        Assert.SkipUnless(Pyrowave.Available, "PyroWave: " + Pyrowave.UnavailableReason);

        using var encoder = new PyrowaveEncoder(Width, Height);
        using var decoder = new PyrowaveDecoder(Width, Height);
        var decoded = new byte[Width * Height * 4];
        var budget = Pyrowave.BytesPerPicture(Width, Height, 300_000_000, 60);

        var wire = encoder.Encode(Picture(Width, Height), budget);
        // A length that runs past the end.
        var broken = (byte[])wire.Clone();
        BinaryPrimitives.WriteInt32LittleEndian(broken, wire.Length * 2);
        Assert.False(decoder.Decode(broken, decoded));
        // Only the first packet of several: not a whole picture.
        var first = BinaryPrimitives.ReadInt32LittleEndian(wire);
        if (first + 4 < wire.Length)
        {
            Assert.False(decoder.Decode(wire.AsSpan(0, first + 4), decoded));
        }

        Assert.True(decoder.Decode(encoder.Encode(Picture(Width, Height, 3), budget), decoded));
    }

    // A desktop-like picture in NV12, BT.709 limited range: soft gradients, hard edges, a few coloured stripes.
    private static byte[] Picture(int width, int height, int shift = 0)
    {
        var nv12 = new byte[width * height * 3 / 2];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var checker = ((x + shift) / 40 + y / 40) % 2 == 0 && x % 200 < 100;
                nv12[y * width + x] = (byte)(16 + ((x + y + shift) % 160) + (checker ? 40 : 0));
            }
        }

        var chroma = width * height;
        for (var y = 0; y < height / 2; y++)
        {
            for (var x = 0; x < width / 2; x++)
            {
                nv12[chroma + y * width + x * 2] = (byte)(128 + (y / 30 % 3 - 1) * 40);
                nv12[chroma + y * width + x * 2 + 1] = (byte)(128 + (x / 50 % 3 - 1) * 40);
            }
        }

        return nv12;
    }

    // What the source looks like through the same colour conversion the decoder uses.
    private static unsafe byte[] Reference(byte[] nv12, int width, int height)
    {
        var u = new byte[width * height / 4];
        var v = new byte[width * height / 4];
        for (var index = 0; index < u.Length; index++)
        {
            u[index] = nv12[width * height + index * 2];
            v[index] = nv12[width * height + index * 2 + 1];
        }

        var bgrx = new byte[width * height * 4];
        fixed (byte* y = nv12)
        fixed (byte* pu = u)
        fixed (byte* pv = v)
        {
            I420Convert.ToBgrx(y, width, pu, pv, width / 2, width, height, bgrx, YuvMatrix.Bt709);
        }

        return bgrx;
    }

    private static double Psnr(byte[] expected, byte[] actual)
    {
        double sum = 0;
        long count = 0;
        for (var index = 0; index < expected.Length; index += 4)
        {
            for (var channel = 0; channel < 3; channel++)
            {
                var difference = expected[index + channel] - actual[index + channel];
                sum += difference * difference;
                count++;
            }
        }

        var mse = sum / count;
        return mse == 0 ? 99 : 10 * Math.Log10(255.0 * 255.0 / mse);
    }
}
