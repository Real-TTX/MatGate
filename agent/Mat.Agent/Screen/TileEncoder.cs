using Mat.Remote.Contracts.Desk;

namespace Matgate.Agent.Screen;

// One "screen.tiles" message to send: the rectangle that changed (all of the screen for a key picture) and its packed pixels.
public sealed record TileFrame(int X, int Y, int Width, int Height, bool Whole, byte[] Packed);

// The picture "tiles" of the Desk-API for the agent's desk mode (docs/thixdesk-plan.md): instead of H.264, the rectangle of the screen that
// changed since the last picture, as BGRX rows in zlib - lossless, and a viewer needs no decoder. The capture says only that the screen changed,
// not where, so the rectangle is found by comparing with the picture before; the packing is ScreenTiles, the class Matgate's own session for
// apps and the viewers use, too.
public sealed class TileEncoder(int width, int height)
{
    private byte[]? _previous;

    public int Width { get; } = width;

    public int Height { get; } = height;

    // The next tile for a picture of Width x Height pixels (BGRX, rows of Width * 4 bytes without gaps): the whole picture for the first one or
    // when asked for a key picture, otherwise the smallest rectangle that holds every pixel that changed - null when none did.
    public TileFrame? Next(ReadOnlySpan<byte> picture, bool key) => Next(picture, key, (0, 0, Width, Height));

    // The same for one part of the picture (one monitor of several): changes outside it are not looked for.
    public TileFrame? Next(ReadOnlySpan<byte> picture, bool key, (int X, int Y, int Width, int Height) part)
    {
        var stride = Width * 4;
        if (picture.Length < stride * Height)
        {
            throw new ArgumentException("The picture is smaller than its size.", nameof(picture));
        }

        picture = picture[..(stride * Height)];
        if (_previous is null || key)
        {
            _previous ??= new byte[picture.Length];
            picture.CopyTo(_previous);
            return new TileFrame(0, 0, Width, Height, true, ScreenTiles.Pack(picture, stride, 0, 0, Width, Height));
        }

        int top = -1, bottom = -1, left = part.Width, right = -1;
        for (var row = part.Y; row < part.Y + part.Height; row++)
        {
            var now = picture.Slice((row * stride) + (part.X * 4), part.Width * 4);
            var before = _previous.AsSpan((row * stride) + (part.X * 4), part.Width * 4);
            if (now.SequenceEqual(before))
            {
                continue;
            }

            // The fourth byte of a pixel is not shown: a row that differs in nothing else did not change.
            var first = FirstDifference(now, before);
            if (first < 0)
            {
                continue;
            }

            var last = LastDifference(now, before);
            top = top < 0 ? row : top;
            bottom = row;
            left = Math.Min(left, first);
            right = Math.Max(right, last);
        }

        if (top < 0)
        {
            return null;
        }

        left += part.X;
        right += part.X;
        var tileWidth = right - left + 1;
        var tileHeight = bottom - top + 1;
        for (var row = top; row <= bottom; row++)
        {
            picture.Slice((row * stride) + (left * 4), tileWidth * 4).CopyTo(_previous.AsSpan((row * stride) + (left * 4)));
        }

        return new TileFrame(left, top, tileWidth, tileHeight, false, ScreenTiles.Pack(picture, stride, left, top, tileWidth, tileHeight));
    }

    // A tile as messages of at most `limit` packed bytes: a large picture that does not compress (a photograph over several monitors) goes out in strips - the server between
    // host and viewer drops the whole connection at a larger message.
    public static IEnumerable<TileFrame> Pieces(TileFrame tile, byte[] picture, int stride, int limit)
    {
        if (tile.Packed.Length <= limit || tile.Height < 2)
        {
            yield return tile;
            yield break;
        }

        var strips = Math.Min(tile.Height, (tile.Packed.Length / limit) + 1);
        for (var i = 0; i < strips; i++)
        {
            var top = tile.Height * i / strips;
            var height = (tile.Height * (i + 1) / strips) - top;
            var strip = tile with { Y = tile.Y + top, Height = height, Packed = ScreenTiles.Pack(picture, stride, tile.X, tile.Y + top, tile.Width, height) };
            foreach (var piece in Pieces(strip, picture, stride, limit))
            {
                yield return piece;
            }
        }
    }

    // The first pixel of the row that differs in blue, green or red; -1 when none does.
    private static int FirstDifference(ReadOnlySpan<byte> now, ReadOnlySpan<byte> before)
    {
        for (var index = 0; index + 3 < now.Length; index += 4)
        {
            if (now[index] != before[index] || now[index + 1] != before[index + 1] || now[index + 2] != before[index + 2])
            {
                return index / 4;
            }
        }

        return -1;
    }

    private static int LastDifference(ReadOnlySpan<byte> now, ReadOnlySpan<byte> before)
    {
        for (var index = now.Length - 4; index >= 0; index -= 4)
        {
            if (now[index] != before[index] || now[index + 1] != before[index + 1] || now[index + 2] != before[index + 2])
            {
                return index / 4;
            }
        }

        return -1;
    }
}

// The tile encoder in the place of the H.264 encoder in the screen session's loop: the buffer it is given is the BGRX picture (not NV12), and
// what it makes goes to the session's callback as a tile.
// `parts`: the monitors in a picture of several, each looked at on its own - a mouse on one and a clock on another are two small tiles, not one across both.
internal sealed class TileVideoEncoder(int width, int height, Action<TileFrame, int, int> send, IReadOnlyList<(int X, int Y, int Width, int Height)>? parts = null) : IVideoEncoder
{
    // Below AgentWire.MaxMessageBytes, with room for the header.
    private const int MaxPacked = AgentWire.MaxMessageBytes - (64 * 1024);

    private readonly IReadOnlyList<(int X, int Y, int Width, int Height)> _parts = parts ?? [(0, 0, width, height)];
    private readonly TileEncoder _tiles = new(width, height);

    public int Width => _tiles.Width;

    public int Height => _tiles.Height;

    public string Name => "zlib";

    public bool Encode(byte[] picture, bool keyFrame)
    {
        foreach (var part in _parts)
        {
            if (_tiles.Next(picture, keyFrame, part) is { } tile)
            {
                foreach (var piece in TileEncoder.Pieces(tile, picture, Width * 4, MaxPacked))
                {
                    send(piece, Width, Height);
                }
            }

            if (keyFrame)
            {
                // A key picture is the whole one, once.
                break;
            }
        }

        return true;
    }

    public void Dispose()
    {
    }
}
