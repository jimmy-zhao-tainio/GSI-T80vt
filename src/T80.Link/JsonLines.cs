using System.Text;
using System.Text.Json;

namespace T80.Link;

// Keep the original UTF-8 bytes, including any escaped VT. Each line stays
// valid until the next read. Check the bound before extending the buffer.
internal sealed class JsonLines(Stream source, int limit)
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private byte[] buffer = new byte[8192];
    private int start, end;

    internal async ValueTask<ReadOnlyMemory<byte>> ReadAsync(CancellationToken token = default)
    {
        int search = start;
        while (true)
        {
            int lf = Array.IndexOf(buffer, (byte)'\n', search, end - search);
            if (lf >= 0)
            {
                int length = lf - start;
                if (length > 0 && buffer[lf - 1] == '\r') length--;
                if (length > limit) throw TooLong();
                // The terminal reads CR or LF as a line boundary. Never let
                // a bare CR split one validated request into several records.
                if (Array.IndexOf(buffer, (byte)'\r', start, length) >= 0)
                    throw new InvalidDataException("Unexpected carriage return inside a JSON line.");
                Utf8.GetCharCount(buffer, start, length);
                var line = buffer.AsMemory(start, lf + 1 - start);
                start = lf + 1;
                return line;
            }

            if (start != 0)
            {
                Buffer.BlockCopy(buffer, start, buffer, 0, end - start);
                end -= start;
                start = 0;
            }
            if (end == buffer.Length)
            {
                if (end >= limit + 2) throw TooLong();
                Array.Resize(ref buffer, Math.Min(limit + 2, end * 2));
            }

            search = end;
            int n = await source.ReadAsync(buffer.AsMemory(end), token);
            if (n == 0)
            {
                if (end == 0) return default;
                buffer[end++] = (byte)'\n';
            }
            else end += n;
        }
    }

    private InvalidDataException TooLong() => new($"JSON line exceeds {limit} bytes.");

    // Consume the whole document even when the discriminator comes first.
    // Avoid building an object tree for multi-megabyte screen snapshots.
    internal static bool Matches(ReadOnlyMemory<byte> line, ReadOnlySpan<byte> key, ReadOnlySpan<byte> value)
    {
        var reader = new Utf8JsonReader(line.Span);
        bool match = false;
        while (reader.Read())
        {
            if (reader.CurrentDepth != 1 || reader.TokenType != JsonTokenType.PropertyName ||
                !reader.ValueTextEquals(key)) continue;
            reader.Read();
            match = reader.TokenType == JsonTokenType.String && reader.ValueTextEquals(value);
        }
        return match;
    }
}
