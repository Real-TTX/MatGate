namespace Matgate.Display.Video;

// Unpacks a .bz2 file (one stream, as bzip2 writes it): what OpenH264Binary needs for Cisco's downloads, without a compression
// package for the one format. Checks every block's CRC and the stream's. InvalidDataException for anything that is not a valid
// stream, or when the output would grow past the limit given.
internal static class BZip2
{
    private const int MaxGroups = 6;
    private const int MaxCodeLength = 20;
    private const int GroupSize = 50;
    private const ulong BlockMagic = 0x314159265359;
    private const ulong EndMagic = 0x177245385090;

    private static readonly uint[] CrcTable = MakeCrcTable();

    public static void Decompress(ReadOnlySpan<byte> packed, Stream output, long limit)
    {
        var bits = new BitReader(packed);
        if (bits.Read(8) != 'B' || bits.Read(8) != 'Z' || bits.Read(8) != 'h')
        {
            throw new InvalidDataException("Not a bzip2 stream.");
        }

        var level = (int)bits.Read(8) - '0';
        if (level is < 1 or > 9)
        {
            throw new InvalidDataException("Not a bzip2 stream: unknown block size.");
        }

        var blockMax = level * 100_000;
        var tt = new int[blockMax];
        var written = 0L;
        var combined = 0u;
        var buffer = new byte[64 * 1024];
        while (true)
        {
            var magic = ((ulong)bits.Read(24) << 24) | bits.Read(24);
            var crc = bits.Read(32);
            if (magic == EndMagic)
            {
                if (crc != combined)
                {
                    throw new InvalidDataException("The bzip2 stream's CRC does not match.");
                }

                return;
            }

            if (magic != BlockMagic)
            {
                throw new InvalidDataException("A bzip2 block is damaged.");
            }

            var length = ReadBlock(ref bits, tt, blockMax, out var origin);
            var blockCrc = WriteBlock(tt, length, origin, output, buffer, ref written, limit);
            if (blockCrc != crc)
            {
                throw new InvalidDataException("A bzip2 block's CRC does not match.");
            }

            combined = ((combined << 1) | (combined >> 31)) ^ blockCrc;
        }
    }

    // Reads one block up to the Burrows-Wheeler transform: tt gets the bytes in its low 8 bits; the length is returned.
    private static int ReadBlock(ref BitReader bits, int[] tt, int blockMax, out int origin)
    {
        if (bits.Read(1) != 0)
        {
            throw new InvalidDataException("Randomised bzip2 blocks (bzip2 0.9.0 and older) are not supported.");
        }

        origin = (int)bits.Read(24);

        // The bytes the block uses, as 16 ranges of 16.
        Span<byte> used = stackalloc byte[256];
        var usedCount = 0;
        var ranges = bits.Read(16);
        for (var range = 0; range < 16; range++)
        {
            if ((ranges & (0x8000u >> range)) == 0)
            {
                continue;
            }

            var inRange = bits.Read(16);
            for (var i = 0; i < 16; i++)
            {
                if ((inRange & (0x8000u >> i)) != 0)
                {
                    used[usedCount++] = (byte)(range * 16 + i);
                }
            }
        }

        if (usedCount == 0)
        {
            throw new InvalidDataException("A bzip2 block uses no bytes.");
        }

        var alphabet = usedCount + 2;
        var groups = (int)bits.Read(3);
        var selectorCount = (int)bits.Read(15);
        if (groups is < 2 or > MaxGroups || selectorCount < 1)
        {
            throw new InvalidDataException("A bzip2 block's tables are damaged.");
        }

        // Which table each run of 50 symbols takes, move-to-front coded in unary. bzip2 1.0.8 may write more than it needs
        // (up to 32767): those past 18002 are read and dropped.
        Span<byte> order = stackalloc byte[MaxGroups];
        for (var i = 0; i < groups; i++)
        {
            order[i] = (byte)i;
        }

        var selectors = new byte[Math.Min(selectorCount, 18002)];
        for (var i = 0; i < selectorCount; i++)
        {
            var index = 0;
            while (bits.Read(1) != 0)
            {
                if (++index >= groups)
                {
                    throw new InvalidDataException("A bzip2 block's selectors are damaged.");
                }
            }

            var group = order[index];
            for (var j = index; j > 0; j--)
            {
                order[j] = order[j - 1];
            }

            order[0] = group;
            if (i < selectors.Length)
            {
                selectors[i] = group;
            }
        }

        // The Huffman tables, as code lengths given as differences.
        var tables = new Huffman[groups];
        var lengths = new byte[alphabet];
        for (var t = 0; t < groups; t++)
        {
            var current = (int)bits.Read(5);
            for (var symbol = 0; symbol < alphabet; symbol++)
            {
                while (true)
                {
                    if (current is < 1 or > MaxCodeLength)
                    {
                        throw new InvalidDataException("A bzip2 block's code lengths are damaged.");
                    }

                    if (bits.Read(1) == 0)
                    {
                        break;
                    }

                    current += bits.Read(1) == 0 ? 1 : -1;
                }

                lengths[symbol] = (byte)current;
            }

            tables[t] = new Huffman(lengths);
        }

        // The symbols: runs of the first byte in the move-to-front list (RUNA, RUNB), positions in that list, end of block.
        Span<byte> mtf = stackalloc byte[256];
        used[..usedCount].CopyTo(mtf);
        Span<int> counts = stackalloc int[256];
        counts.Clear();
        var endOfBlock = usedCount + 1;
        var length = 0;
        var run = 0;
        var runWeight = 1;
        var selector = 0;
        var left = 0;
        Huffman table = tables[0];
        while (true)
        {
            if (left == 0)
            {
                if (selector >= selectors.Length)
                {
                    throw new InvalidDataException("A bzip2 block has more symbols than selectors.");
                }

                table = tables[selectors[selector++]];
                left = GroupSize;
            }

            left--;
            var symbol = table.Decode(ref bits);
            if (symbol <= 1)
            {
                run += runWeight << symbol;
                runWeight <<= 1;
                if (run > blockMax)
                {
                    throw new InvalidDataException("A bzip2 block is larger than its header says.");
                }

                continue;
            }

            if (run > 0)
            {
                if (length + run > blockMax)
                {
                    throw new InvalidDataException("A bzip2 block is larger than its header says.");
                }

                var value = mtf[0];
                counts[value] += run;
                tt.AsSpan(length, run).Fill(value);
                length += run;
                run = 0;
                runWeight = 1;
            }

            if (symbol == endOfBlock)
            {
                break;
            }

            if (length >= blockMax)
            {
                throw new InvalidDataException("A bzip2 block is larger than its header says.");
            }

            var position = symbol - 1;
            var moved = mtf[position];
            mtf[..position].CopyTo(mtf[1..]);
            mtf[0] = moved;
            counts[moved]++;
            tt[length++] = moved;
        }

        if (origin >= length)
        {
            throw new InvalidDataException("A bzip2 block's origin is outside it.");
        }

        // The inverse transform's links: for the i-th byte, where the next one is, in the upper 24 bits.
        Span<int> starts = stackalloc int[256];
        var sum = 0;
        for (var i = 0; i < 256; i++)
        {
            starts[i] = sum;
            sum += counts[i];
        }

        for (var i = 0; i < length; i++)
        {
            var value = tt[i] & 0xFF;
            tt[starts[value]++] |= i << 8;
        }

        return length;
    }

    // Walks the transform from the origin, undoes bzip2's first run-length step (four equal bytes and a count) and writes the
    // bytes; the block's CRC.
    private static uint WriteBlock(int[] tt, int length, int origin, Stream output, byte[] buffer, ref long written, long limit)
    {
        var crc = 0xFFFFFFFFu;
        var filled = 0;
        var position = tt[origin] >> 8;
        var last = -1;
        var same = 0;
        for (var i = 0; i < length; i++)
        {
            var entry = tt[position];
            var value = (byte)entry;
            position = entry >> 8;
            int repeat;
            if (same == 4)
            {
                repeat = value;
                same = 0;
                value = (byte)last;
            }
            else
            {
                repeat = 1;
                same = value == last ? same + 1 : 1;
                last = value;
            }

            if (repeat == 0)
            {
                continue;
            }

            written += repeat;
            if (written > limit)
            {
                throw new InvalidDataException("The unpacked bzip2 stream is larger than allowed.");
            }

            for (var r = 0; r < repeat; r++)
            {
                crc = (crc << 8) ^ CrcTable[(crc >> 24) ^ value];
                buffer[filled++] = value;
                if (filled == buffer.Length)
                {
                    output.Write(buffer, 0, filled);
                    filled = 0;
                }
            }
        }

        output.Write(buffer, 0, filled);
        return ~crc;
    }

    private static uint[] MakeCrcTable()
    {
        var table = new uint[256];
        for (var i = 0u; i < 256; i++)
        {
            var c = i << 24;
            for (var k = 0; k < 8; k++)
            {
                c = (c & 0x80000000) != 0 ? (c << 1) ^ 0x04C11DB7 : c << 1;
            }

            table[i] = c;
        }

        return table;
    }

    // A canonical Huffman code, decoded a bit at a time (Cisco's files are a few megabytes: fast enough).
    private sealed class Huffman
    {
        private readonly int[] _first = new int[MaxCodeLength + 2];
        private readonly int[] _count = new int[MaxCodeLength + 2];
        private readonly int[] _offset = new int[MaxCodeLength + 2];
        private readonly int[] _symbols;
        private readonly int _shortest;
        private readonly int _longest;

        public Huffman(byte[] lengths)
        {
            _symbols = new int[lengths.Length];
            _shortest = MaxCodeLength;
            foreach (var length in lengths)
            {
                _count[length]++;
                _shortest = Math.Min(_shortest, length);
                _longest = Math.Max(_longest, length);
            }

            var code = 0;
            var offset = 0;
            for (var length = 1; length <= MaxCodeLength; length++)
            {
                _first[length] = code;
                _offset[length] = offset;
                code = (code + _count[length]) << 1;
                offset += _count[length];
            }

            var next = (int[])_offset.Clone();
            for (var symbol = 0; symbol < lengths.Length; symbol++)
            {
                _symbols[next[lengths[symbol]]++] = symbol;
            }
        }

        public int Decode(ref BitReader bits)
        {
            var code = (int)bits.Read(_shortest);
            for (var length = _shortest; length <= _longest; length++)
            {
                var index = code - _first[length];
                if (index >= 0 && index < _count[length])
                {
                    return _symbols[_offset[length] + index];
                }

                code = (code << 1) | (int)bits.Read(1);
            }

            throw new InvalidDataException("A bzip2 block holds a code that is not in its table.");
        }
    }

    private ref struct BitReader(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _position;
        private ulong _buffer;
        private int _available;

        // The next `count` bits (at most 32), most significant first.
        public uint Read(int count)
        {
            while (_available < count)
            {
                if (_position >= _data.Length)
                {
                    throw new InvalidDataException("The bzip2 stream ends too early.");
                }

                _buffer = (_buffer << 8) | _data[_position++];
                _available += 8;
            }

            _available -= count;
            return (uint)(_buffer >> _available) & (uint)((1UL << count) - 1);
        }
    }
}
