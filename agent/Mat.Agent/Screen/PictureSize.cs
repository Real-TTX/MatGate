namespace Matgate.Agent.Screen;

// How large a video picture may be, and making one smaller by any factor. The H.264 encoders of graphics cards end at 4096 pixels a side, the highest common level of H.264 (5.1/5.2)
// at 36864 blocks of 16 x 16 - several monitors side by side are larger than that. Halving (Nv12) would take more sharpness than needed: 5120 pixels become 4096, not 2560.
internal static unsafe class PictureSize
{
    public const int H264Side = 4096;
    public const long H264Pixels = 36864L * 256;

    // PyroWave and tiles know no such level: this only keeps a picture within what a viewer holds (8192 a side) and a network carries.
    public const int LargeSide = 8192;
    public const long LargePixels = 4L * 3840 * 2160;

    // The largest size with the same shape within the limits, never larger than the picture; even, as 4:2:0 needs.
    public static (int Width, int Height) Fit(int width, int height, int side, long pixels)
    {
        var factor = Math.Min(1.0, Math.Min((double)side / Math.Max(width, height), Math.Sqrt((double)pixels / ((long)width * height))));
        return (Math.Max(2, (int)(width * factor) & ~1), Math.Max(2, (int)(height * factor) & ~1));
    }

    // The BGRA picture `source` (rows `pitch` bytes apart) in the size width x height, rows without gaps: each pixel is the average of what it covers, so text stays readable.
    public static void Shrink(byte* source, int pitch, int sourceWidth, int sourceHeight, byte[] target, int width, int height)
    {
        var columns = Weights(sourceWidth, width);
        var rows = Weights(sourceHeight, height);
        var from = (nint)source;
        var row = width * 4;
        fixed (byte* pinned = target)
        {
            var to = (nint)pinned;
            Parallel.For(0, (height + 15) / 16, block =>
            {
                var sums = new int[width * 3];
                for (var y = block * 16; y < Math.Min(height, (block + 1) * 16); y++)
                {
                    Array.Clear(sums);
                    var (firstRow, rowWeights) = rows[y];
                    for (var i = 0; i < rowWeights.Length; i++)
                    {
                        AddRow((byte*)from + ((long)(firstRow + i) * pitch), rowWeights[i], columns, sums);
                    }

                    var line = (byte*)to + ((long)y * row);
                    for (var x = 0; x < width; x++)
                    {
                        line[x * 4] = (byte)((sums[x * 3] + (1 << 15)) >> 16);
                        line[(x * 4) + 1] = (byte)((sums[(x * 3) + 1] + (1 << 15)) >> 16);
                        line[(x * 4) + 2] = (byte)((sums[(x * 3) + 2] + (1 << 15)) >> 16);
                        line[(x * 4) + 3] = 255;
                    }
                }
            });
        }
    }

    private static void AddRow(byte* line, int rowWeight, (int First, int[] Weights)[] columns, int[] sums)
    {
        for (var x = 0; x < columns.Length; x++)
        {
            var (first, weights) = columns[x];
            var pixel = line + (first * 4);
            int b = 0, g = 0, r = 0;
            foreach (var weight in weights)
            {
                b += pixel[0] * weight;
                g += pixel[1] * weight;
                r += pixel[2] * weight;
                pixel += 4;
            }

            sums[x * 3] += b * rowWeight;
            sums[(x * 3) + 1] += g * rowWeight;
            sums[(x * 3) + 2] += r * rowWeight;
        }
    }

    // For each pixel of the smaller side: the first pixel of the larger one it covers, and how much of each (256 together).
    internal static (int First, int[] Weights)[] Weights(int from, int to)
    {
        var step = (double)from / to;
        var all = new (int, int[])[to];
        for (var i = 0; i < to; i++)
        {
            var start = i * step;
            var end = Math.Min(from, start + step);
            var first = Math.Min(from - 1, (int)start);
            var last = Math.Clamp((int)Math.Ceiling(end - 1e-9) - 1, first, from - 1);
            var weights = new int[last - first + 1];
            var sum = 0;
            var largest = 0;
            for (var j = 0; j < weights.Length; j++)
            {
                var covered = Math.Min(end, first + j + 1) - Math.Max(start, first + j);
                weights[j] = (int)Math.Round(covered / step * 256);
                sum += weights[j];
                largest = weights[j] > weights[largest] ? j : largest;
            }

            weights[largest] += 256 - sum;
            all[i] = (first, weights);
        }

        return all;
    }
}
