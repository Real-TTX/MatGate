using Xunit;

namespace Matgate.Display.Video.Tests;

// The small bzip2 unpacker OpenH264Binary takes for Cisco's downloads, against a file made by bzip2 itself (bzip2/sample.bz2: "bzip2 -1" of
// Sample(), two blocks) and against damaged input.
public sealed class BZip2Tests
{
    // Runs of 1 to 6 and of 255, 259 and 260 equal bytes (bzip2's own run-length step: four bytes and a count, a count of 0 and the
    // largest), 110000 bytes without runs (a second block at "-1") and 1000 bytes that hardly repeat.
    private static byte[] Sample()
    {
        int[] runs = [1, 2, 3, 4, 5, 6, 255, 259, 260];
        var bytes = new List<byte>(261_000);
        for (var k = 0; bytes.Count < 150_000; k++)
        {
            var value = (byte)((k * 41 + 7) % 256);
            for (var j = 0; j < runs[k % runs.Length] && bytes.Count < 150_000; j++)
            {
                bytes.Add(value);
            }
        }

        for (var i = 0; i < 110_000; i++)
        {
            bytes.Add((byte)(i * 7 % 251));
        }

        var x = 1;
        for (var i = 0; i < 1000; i++)
        {
            x = (x * 75 + 74) % 65537;
            bytes.Add((byte)(x % 256));
        }

        return [.. bytes];
    }

    private static byte[] Packed() => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "bzip2", "sample.bz2"));

    private static byte[] Unpack(byte[] packed, long limit = long.MaxValue)
    {
        using var output = new MemoryStream();
        BZip2.Decompress(packed, output, limit);
        return output.ToArray();
    }

    [Fact]
    public void A_file_of_bzip2_is_unpacked_to_its_bytes() => Assert.Equal(Sample(), Unpack(Packed()));

    [Fact]
    public void More_than_the_limit_is_refused()
    {
        Assert.Throws<InvalidDataException>(() => Unpack(Packed(), Sample().Length - 1));
        Assert.Equal(Sample().Length, Unpack(Packed(), Sample().Length).Length);
    }

    [Fact]
    public void A_stream_that_ends_too_early_is_refused()
    {
        var packed = Packed();
        Assert.Throws<InvalidDataException>(() => Unpack(packed[..^10]));
        Assert.Throws<InvalidDataException>(() => Unpack(packed[..(packed.Length / 2)]));
    }

    [Fact]
    public void A_changed_byte_is_found()
    {
        // Any change in the data is caught: by the tables' checks, the block's CRC or the stream's.
        var packed = Packed();
        foreach (var at in new[] { 3, 20, 100, packed.Length / 3, packed.Length / 2, packed.Length - 20, packed.Length - 3 })
        {
            var changed = (byte[])packed.Clone();
            changed[at] ^= 0x10;
            Assert.Throws<InvalidDataException>(() => Unpack(changed));
        }
    }

    [Fact]
    public void Other_data_is_not_taken_for_bzip2()
    {
        Assert.Throws<InvalidDataException>(() => Unpack([]));
        Assert.Throws<InvalidDataException>(() => Unpack("PK\x03\x04 not bzip2"u8.ToArray()));
        Assert.Throws<InvalidDataException>(() => Unpack("BZh0"u8.ToArray()));
    }
}
