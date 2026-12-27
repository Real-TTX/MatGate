namespace Matgate.Files;

// How long a WebDAV server may take. A fixed time for the whole request (HttpClient's 100 seconds) cuts off every upload that needs longer; what
// counts is whether something still moves.
internal sealed class WebDavPatience(TimeSpan answer, TimeSpan work, TimeSpan standstill)
{
    public static WebDavPatience Default { get; } = new(TimeSpan.FromSeconds(100), TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(5));

    // The time until the answer begins; for an upload the time without a byte going out, which starts anew with each.
    public TimeSpan For(HttpMethod method) => method.Method switch
    {
        "PUT" => standstill,
        // A folder with a lot in it.
        "MOVE" or "DELETE" => work,
        _ => answer,
    };

    // Passes a stream on; with every read the time starts anew.
    internal sealed class WatchedStream(Stream inner, CancellationTokenSource patience, TimeSpan limit) : Stream
    {
        private void Moved()
        {
            try
            {
                patience.CancelAfter(limit);
            }
            catch (ObjectDisposedException)
            {
                // The server answered before it had everything.
            }
        }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Moved();
            var read = await inner.ReadAsync(buffer, cancellationToken);
            Moved();
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count)
        {
            Moved();
            var read = inner.Read(buffer, offset, count);
            Moved();
            return read;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
