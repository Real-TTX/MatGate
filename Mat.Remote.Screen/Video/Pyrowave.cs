using System.Buffers.Binary;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Matgate.Display.Video;

// PyroWave: the low-latency codec Valve ships in Steam Remote Play for the local network (by Hans-Kristian Arntzen, MIT,
// https://github.com/Themaister/pyrowave). Every picture stands alone (a wavelet transform like JPEG 2000, coded in 64x64
// blocks), encoding and decoding take a few milliseconds on the graphics card (Vulkan compute; on macOS upstream's Metal
// port), and the price is the bit rate: 100-500 Mbit/s instead of the 5-30 of H.264. So it is only ever used on a direct
// connection in the local network (docs/thixdesk-plan.md, step 15), never through a server.
//
// The library is built from a pinned commit by .github/workflows/pyrowave-native.yml and lies in native/pyrowave/<rid>/ as
// pyrowave.dll / libpyrowave.so / libpyrowave.dylib (osx-arm64 only: the Metal port, with our synchronous CPU readback -
// native/pyrowave/build/metal-cpu-decode.patch - and no Intel Macs); programs carry it next to themselves. Its C API
// (pyrowave.h, API 1.0; pyrowave_metal.h has the same functions) is bound here by hand. Pictures go in and out through
// memory (the CPU path of the API): NV12 in from the agent's converter (BT.709, limited range - the same as for H.264),
// YUV 4:2:0 out into I420Convert. The GPU-only path (desktop duplication straight into Vulkan) can come later without
// changing the stream.
//
// A picture on the wire ("screen.video" with picture "pyrowave"): the PyroWave packets of one picture, each as a 32-bit
// little-endian length and its bytes. The decoder takes the packets in any grouping; one picture is complete when all of them
// arrived, and each carries the picture's sequence number, so an old one cannot overwrite a newer one.
public static unsafe class Pyrowave
{
    // What the environment may name instead of the library next to the program (tests, CI on lavapipe).
    public const string LibraryVariable = "MATGATE_PYROWAVE_LIBRARY";

    // The size of a packet the encoder cuts a picture into. On a stream connection its size hardly matters; this one keeps
    // the number of packets of a 1080p picture in the tens.
    public const int PacketBoundary = 64 * 1024;

    private const int Success = 0;
    private const int ChromaSubsampling420 = 0;
    private const int CpuFormatNv12 = 0;
    private const int CpuFormatYuv420P = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct EncoderCreateInfo
    {
        public nint Device;
        public int Width;
        public int Height;
        public int Chroma;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DecoderCreateInfo
    {
        public nint Device;
        public int Width;
        public int Height;
        public int Chroma;
        public byte FragmentPath;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct CpuBuffer
    {
        public nint Data0, Data1, Data2;
        public nuint Stride0, Stride1, Stride2;
        public nuint PlaneSize0, PlaneSize1, PlaneSize2;
        public int Width;
        public int Height;
        public int Format;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RateControl
    {
        public nuint MaximumBitstreamSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Packet
    {
        public nuint Offset;
        public nuint Size;
    }

    private static readonly object Gate = new();
    private static bool _loaded;
    private static string? _unavailable;
    private static nint _device;

    private static delegate* unmanaged[Cdecl]<uint*, uint*, uint*, void> _getApiVersion;
    private static delegate* unmanaged[Cdecl]<nint*, int> _createDefaultDevice;
    private static delegate* unmanaged[Cdecl]<EncoderCreateInfo*, nint*, int> _encoderCreate;
    private static delegate* unmanaged[Cdecl]<nint, CpuBuffer*, RateControl*, int> _encoderEncodeCpu;
    private static delegate* unmanaged[Cdecl]<nint, nuint, nuint*, int> _encoderComputeNumPackets;
    private static delegate* unmanaged[Cdecl]<nint, Packet*, nuint, nuint*, void*, nuint, int> _encoderPacketize;
    private static delegate* unmanaged[Cdecl]<nint, void> _encoderDestroy;
    private static delegate* unmanaged[Cdecl]<DecoderCreateInfo*, nint*, int> _decoderCreate;
    private static delegate* unmanaged[Cdecl]<nint, void> _decoderClear;
    private static delegate* unmanaged[Cdecl]<nint, void*, nuint, int> _decoderPushPacket;
    private static delegate* unmanaged[Cdecl]<nint, byte, byte> _decoderIsReady;
    private static delegate* unmanaged[Cdecl]<nint, CpuBuffer*, int> _decoderDecodeCpu;
    private static delegate* unmanaged[Cdecl]<nint, void> _decoderDestroy;

    // Null when the library loaded and a Vulkan device opened; otherwise why not, in words for the log and the statistics.
    // The first call does the work (a few hundred milliseconds: Vulkan starts), so ask it off the hot path.
    public static string? UnavailableReason
    {
        get
        {
            EnsureLoaded();
            return _unavailable;
        }
    }

    public static bool Available => UnavailableReason is null;

    // Whether native/pyrowave has a library for this system at all: Windows and Linux (Vulkan), macOS on Apple silicon
    // (Metal). An Intel Mac has none - the Metal port needs an Apple7 GPU.
    public static bool HasBuild =>
        OperatingSystem.IsWindows() || OperatingSystem.IsLinux() ||
        (OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64);

    // The one device of the process; encoders and decoders share it (the library locks its queue itself).
    internal static nint Device
    {
        get
        {
            EnsureLoaded();
            return _unavailable is null ? _device : throw new InvalidOperationException("PyroWave is not available: " + _unavailable);
        }
    }

    private static void EnsureLoaded()
    {
        if (Volatile.Read(ref _loaded))
        {
            return;
        }

        lock (Gate)
        {
            if (_loaded)
            {
                return;
            }

            try
            {
                _unavailable = Load();
            }
            catch (Exception exception)
            {
                _unavailable = "PyroWave did not start: " + exception.Message;
            }

            Volatile.Write(ref _loaded, true);
        }
    }

    private static string? Load()
    {
        var library = OpenLibrary();
        if (library == 0)
        {
            return "the PyroWave library is not there";
        }

        _getApiVersion = (delegate* unmanaged[Cdecl]<uint*, uint*, uint*, void>)NativeLibrary.GetExport(library, "pyrowave_get_api_version");
        uint major, minor, patch;
        _getApiVersion(&major, &minor, &patch);
        if (major != 1)
        {
            return $"PyroWave API {major}.{minor}.{patch} is not the 1.x this program was written for";
        }

        _createDefaultDevice = (delegate* unmanaged[Cdecl]<nint*, int>)NativeLibrary.GetExport(library, "pyrowave_create_default_device");
        _encoderCreate = (delegate* unmanaged[Cdecl]<EncoderCreateInfo*, nint*, int>)NativeLibrary.GetExport(library, "pyrowave_encoder_create");
        _encoderEncodeCpu = (delegate* unmanaged[Cdecl]<nint, CpuBuffer*, RateControl*, int>)NativeLibrary.GetExport(library, "pyrowave_encoder_encode_cpu");
        _encoderComputeNumPackets = (delegate* unmanaged[Cdecl]<nint, nuint, nuint*, int>)NativeLibrary.GetExport(library, "pyrowave_encoder_compute_num_packets");
        _encoderPacketize = (delegate* unmanaged[Cdecl]<nint, Packet*, nuint, nuint*, void*, nuint, int>)NativeLibrary.GetExport(library, "pyrowave_encoder_packetize");
        _encoderDestroy = (delegate* unmanaged[Cdecl]<nint, void>)NativeLibrary.GetExport(library, "pyrowave_encoder_destroy");
        _decoderCreate = (delegate* unmanaged[Cdecl]<DecoderCreateInfo*, nint*, int>)NativeLibrary.GetExport(library, "pyrowave_decoder_create");
        _decoderClear = (delegate* unmanaged[Cdecl]<nint, void>)NativeLibrary.GetExport(library, "pyrowave_decoder_clear");
        _decoderPushPacket = (delegate* unmanaged[Cdecl]<nint, void*, nuint, int>)NativeLibrary.GetExport(library, "pyrowave_decoder_push_packet");
        _decoderIsReady = (delegate* unmanaged[Cdecl]<nint, byte, byte>)NativeLibrary.GetExport(library, "pyrowave_decoder_decode_is_ready");
        _decoderDecodeCpu = (delegate* unmanaged[Cdecl]<nint, CpuBuffer*, int>)NativeLibrary.GetExport(library, "pyrowave_decoder_decode_cpu_buffer_synchronous");
        _decoderDestroy = (delegate* unmanaged[Cdecl]<nint, void>)NativeLibrary.GetExport(library, "pyrowave_decoder_destroy");

        nint device;
        var result = _createDefaultDevice(&device);
        if (result != Success || device == 0)
        {
            // -5 is PYROWAVE_ERROR_NO_VULKAN of the Vulkan library: no driver, or a machine without a graphics card (servers,
            // containers). The Metal library of macOS says -5 (PYROWAVE_ERROR_UNSUPPORTED_DEVICE) for a GPU before Apple7.
            if (OperatingSystem.IsMacOS())
            {
                return result == -5 ? "this Mac's graphics cannot run PyroWave (Apple silicon M1 or later)" : $"no Metal device for PyroWave (error {result})";
            }

            return result == -5 ? "this computer has no Vulkan" : $"no Vulkan device for PyroWave (error {result})";
        }

        // A device is not enough: some (lavapipe, Mesa's Vulkan on the processor; older graphics cards) open one and then cannot run the codec's shaders. One small
        // encoder and decoder decide.
        var probe = new EncoderCreateInfo { Device = device, Width = 64, Height = 64, Chroma = ChromaSubsampling420 };
        nint encoder;
        result = _encoderCreate(&probe, &encoder);
        if (result != Success)
        {
            return $"the graphics card cannot run PyroWave (error {result})";
        }

        _encoderDestroy(encoder);
        var decoderProbe = new DecoderCreateInfo { Device = device, Width = 64, Height = 64, Chroma = ChromaSubsampling420, FragmentPath = 0 };
        nint decoder;
        result = _decoderCreate(&decoderProbe, &decoder);
        if (result != Success)
        {
            return $"the graphics card cannot run PyroWave's decoder (error {result})";
        }

        _decoderDestroy(decoder);
        _device = device;
        LibraryVersion = $"{major}.{minor}.{patch}";
        return null;
    }

    // The library: the path in MATGATE_PYROWAVE_LIBRARY, else next to the program (and in runtimes/<rid>/native, where a
    // NuGet-style layout puts it), else what the system's loader finds under the name.
    private static nint OpenLibrary()
    {
        var named = Environment.GetEnvironmentVariable(LibraryVariable);
        if (!string.IsNullOrWhiteSpace(named))
        {
            return NativeLibrary.TryLoad(named, out var fromVariable) ? fromVariable : 0;
        }

        var file = OperatingSystem.IsWindows() ? "pyrowave.dll" : OperatingSystem.IsMacOS() ? "libpyrowave.dylib" : "libpyrowave.so";
        var rid = RuntimeInformation.RuntimeIdentifier;
        foreach (var candidate in new[]
                 {
                     Path.Combine(AppContext.BaseDirectory, file),
                     Path.Combine(AppContext.BaseDirectory, "runtimes", rid, "native", file),
                 })
        {
            if (File.Exists(candidate) && NativeLibrary.TryLoad(candidate, out var handle))
            {
                return handle;
            }
        }

        // A single-file program extracts its native libraries elsewhere; the loader's own search finds them there.
        return NativeLibrary.TryLoad("pyrowave", typeof(Pyrowave).Assembly, DllImportSearchPath.SafeDirectories | DllImportSearchPath.AssemblyDirectory, out var searched)
            ? searched
            : 0;
    }

    public static string? LibraryVersion { get; private set; }

    internal static void Check(int result, string what)
    {
        if (result != Success)
        {
            throw new InvalidOperationException($"PyroWave: {what} failed (error {result})");
        }
    }

    internal static nint CreateEncoder(int width, int height)
    {
        var info = new EncoderCreateInfo { Device = Device, Width = width, Height = height, Chroma = ChromaSubsampling420 };
        nint encoder;
        Check(_encoderCreate(&info, &encoder), "creating the encoder");
        return encoder;
    }

    internal static int EncodeNv12(nint encoder, byte* nv12, int width, int height, int maximumBytes)
    {
        var lumaSize = (nuint)(width * height);
        var buffer = new CpuBuffer
        {
            Data0 = (nint)nv12,
            Data1 = (nint)(nv12 + lumaSize),
            Data2 = 0,
            Stride0 = (nuint)width,
            Stride1 = (nuint)width,
            Stride2 = 0,
            PlaneSize0 = lumaSize,
            PlaneSize1 = lumaSize / 2,
            PlaneSize2 = 0,
            Width = width,
            Height = height,
            Format = CpuFormatNv12,
        };
        var rate = new RateControl { MaximumBitstreamSize = (nuint)maximumBytes };
        return _encoderEncodeCpu(encoder, &buffer, &rate);
    }

    internal static int CountPackets(nint encoder, out int count)
    {
        nuint packets;
        var result = _encoderComputeNumPackets(encoder, PacketBoundary, &packets);
        count = (int)packets;
        return result;
    }

    internal static int Packetize(nint encoder, Packet* packets, int capacity, byte* bitstream, int size, out int count)
    {
        nuint written = (nuint)capacity;
        var result = _encoderPacketize(encoder, packets, PacketBoundary, &written, bitstream, (nuint)size);
        count = (int)written;
        return result;
    }

    internal static void DestroyEncoder(nint encoder) => _encoderDestroy(encoder);

    internal static nint CreateDecoder(int width, int height)
    {
        var info = new DecoderCreateInfo { Device = Device, Width = width, Height = height, Chroma = ChromaSubsampling420, FragmentPath = 0 };
        nint decoder;
        Check(_decoderCreate(&info, &decoder), "creating the decoder");
        return decoder;
    }

    internal static int PushPacket(nint decoder, byte* data, int size) => _decoderPushPacket(decoder, data, (nuint)size);

    internal static bool IsReady(nint decoder, bool allowPartial) => _decoderIsReady(decoder, allowPartial ? (byte)1 : (byte)0) != 0;

    internal static int DecodeYuv420(nint decoder, byte* y, byte* u, byte* v, int width, int height)
    {
        var chromaWidth = width / 2;
        var chromaHeight = height / 2;
        var buffer = new CpuBuffer
        {
            Data0 = (nint)y,
            Data1 = (nint)u,
            Data2 = (nint)v,
            Stride0 = (nuint)width,
            Stride1 = (nuint)chromaWidth,
            Stride2 = (nuint)chromaWidth,
            PlaneSize0 = (nuint)(width * height),
            PlaneSize1 = (nuint)(chromaWidth * chromaHeight),
            PlaneSize2 = (nuint)(chromaWidth * chromaHeight),
            Width = width,
            Height = height,
            Format = CpuFormatYuv420P,
        };
        return _decoderDecodeCpu(decoder, &buffer);
    }

    internal static void ClearDecoder(nint decoder) => _decoderClear(decoder);

    internal static void DestroyDecoder(nint decoder) => _decoderDestroy(decoder);

    // The bytes the encoder may spend on one picture for a bit rate and a frame rate, within what the codec handles well:
    // below about 0.5 bits a pixel the picture smears, above 8 it gains nothing.
    public static int BytesPerPicture(int width, int height, long bitsPerSecond, int framesPerSecond)
    {
        var budget = bitsPerSecond / Math.Max(1, framesPerSecond) / 8;
        var pixels = (long)width * height;
        return (int)Math.Clamp(budget, pixels / 16, pixels);
    }
}

// Pictures into PyroWave for one size; not thread safe (one capture loop uses it). The input is NV12 as the agent's converter
// makes it; the output is one picture in the wire form described on Pyrowave.
public sealed unsafe class PyrowaveEncoder : IDisposable
{
    private nint _encoder;
    private byte[] _bitstream = [];
    private Pyrowave.Packet[] _packets = [];

    public PyrowaveEncoder(int width, int height)
    {
        if (width <= 0 || height <= 0 || width % 2 != 0 || height % 2 != 0)
        {
            throw new ArgumentException($"PyroWave needs an even size, not {width}x{height}.");
        }

        Width = width;
        Height = height;
        _encoder = Pyrowave.CreateEncoder(width, height);
    }

    public int Width { get; }

    public int Height { get; }

    // One NV12 picture (Nv12.Size bytes) at most maximumBytes large (plus a few bytes of framing) - every picture is a key
    // frame, so there is nothing to ask for after a loss.
    public byte[] Encode(ReadOnlySpan<byte> nv12, int maximumBytes)
    {
        ObjectDisposedException.ThrowIf(_encoder == 0, this);
        if (nv12.Length < Width * Height * 3 / 2)
        {
            throw new ArgumentException("The picture is smaller than its size says.", nameof(nv12));
        }

        fixed (byte* source = nv12)
        {
            Pyrowave.Check(Pyrowave.EncodeNv12(_encoder, source, Width, Height, maximumBytes), "encoding a picture");
        }

        Pyrowave.Check(Pyrowave.CountPackets(_encoder, out var count), "counting the packets");
        if (_packets.Length < count)
        {
            _packets = new Pyrowave.Packet[count];
        }

        // The packets never exceed the budget the encoder kept to; a little room for their headers.
        var capacity = maximumBytes + count * 64 + 4096;
        if (_bitstream.Length < capacity)
        {
            _bitstream = new byte[capacity];
        }

        int written;
        fixed (Pyrowave.Packet* packets = _packets)
        fixed (byte* bitstream = _bitstream)
        {
            Pyrowave.Check(Pyrowave.Packetize(_encoder, packets, count, bitstream, _bitstream.Length, out written), "cutting the picture into packets");
        }

        var total = 0;
        for (var index = 0; index < written; index++)
        {
            total += 4 + (int)_packets[index].Size;
        }

        var output = new byte[total];
        var at = 0;
        for (var index = 0; index < written; index++)
        {
            var packet = _packets[index];
            BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(at), (int)packet.Size);
            _bitstream.AsSpan((int)packet.Offset, (int)packet.Size).CopyTo(output.AsSpan(at + 4));
            at += 4 + (int)packet.Size;
        }

        return output;
    }

    public void Dispose()
    {
        if (_encoder != 0)
        {
            Pyrowave.DestroyEncoder(_encoder);
            _encoder = 0;
        }
    }
}

// PyroWave pictures back into BGRX (four bytes a pixel, as I420Convert writes them) for one size; not thread safe.
public sealed unsafe class PyrowaveDecoder : IDisposable
{
    private nint _decoder;
    private readonly byte[] _y;
    private readonly byte[] _u;
    private readonly byte[] _v;

    public PyrowaveDecoder(int width, int height)
    {
        if (width <= 0 || height <= 0 || width % 2 != 0 || height % 2 != 0)
        {
            throw new ArgumentException($"PyroWave needs an even size, not {width}x{height}.");
        }

        Width = width;
        Height = height;
        _decoder = Pyrowave.CreateDecoder(width, height);
        _y = new byte[width * height];
        _u = new byte[width * height / 4];
        _v = new byte[width * height / 4];
    }

    public int Width { get; }

    public int Height { get; }

    // The same into a picture as OpenH264Decoder fills it (a viewer keeps one for both codecs).
    public bool Decode(ReadOnlySpan<byte> picture, BgrxPicture target)
    {
        target.Size(Width, Height);
        return Decode(picture, target.Pixels);
    }

    // One picture in the wire form into target (Width * Height * 4 bytes). False when the packets were damaged or did not
    // make a whole picture; the next picture stands on its own anyway.
    public bool Decode(ReadOnlySpan<byte> picture, byte[] target)
    {
        ObjectDisposedException.ThrowIf(_decoder == 0, this);
        var at = 0;
        fixed (byte* data = picture)
        {
            while (at + 4 <= picture.Length)
            {
                var size = BinaryPrimitives.ReadInt32LittleEndian(picture[at..]);
                if (size <= 0 || at + 4 + size > picture.Length)
                {
                    Pyrowave.ClearDecoder(_decoder);
                    return false;
                }

                if (Pyrowave.PushPacket(_decoder, data + at + 4, size) != 0)
                {
                    Pyrowave.ClearDecoder(_decoder);
                    return false;
                }

                at += 4 + size;
            }
        }

        if (at != picture.Length || !Pyrowave.IsReady(_decoder, allowPartial: false))
        {
            Pyrowave.ClearDecoder(_decoder);
            return false;
        }

        fixed (byte* y = _y)
        fixed (byte* u = _u)
        fixed (byte* v = _v)
        {
            if (Pyrowave.DecodeYuv420(_decoder, y, u, v, Width, Height) != 0)
            {
                return false;
            }

            I420Convert.ToBgrx(y, Width, u, v, Width / 2, Width, Height, target, YuvMatrix.Bt709);
        }

        return true;
    }

    public void Dispose()
    {
        if (_decoder != 0)
        {
            Pyrowave.DestroyDecoder(_decoder);
            _decoder = 0;
        }
    }
}
