using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;

namespace T80.Stl;

internal static class StlReader
{
    private const long MaxBytes = 128L * 1024 * 1024;
    private const int RecordBytes = 50;

    internal static Mesh Read(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.SequentialScan);
        if (file.Length > MaxBytes)
            throw new InvalidDataException("STL files may be at most 128 MiB.");

        // Binary headers are arbitrary, including headers beginning with "solid".
        // A matching byte count is a stronger discriminator than a text prefix.
        if (file.Length >= 84)
        {
            file.Position = 80;
            Span<byte> header = stackalloc byte[4];
            file.ReadExactly(header);
            uint count = BinaryPrimitives.ReadUInt32LittleEndian(header);
            if (84L + (long)count * RecordBytes == file.Length)
                return ReadBinary(file, checked((int)count));
            file.Position = 0;
        }

        var builder = new Mesh.Builder(256);
        using var input = new StreamReader(file);
        var text = new Tokens(input);
        while (text.More)
        {
            text.Expect("solid");
            text.SkipName();
            while (true)
            {
                var word = text.Next();
                if (word.Equals("endsolid", StringComparison.OrdinalIgnoreCase))
                    break;
                if (!word.Equals("facet", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Expected an STL facet or endsolid.");
                text.Expect("normal");
                text.Point();
                text.Expect("outer");
                text.Expect("loop");
                builder.Add(text.Vertex(), text.Vertex(), text.Vertex());
                text.Expect("endloop");
                text.Expect("endfacet");
            }
            text.SkipName();
        }
        return builder.Build();
    }

    private static Mesh ReadBinary(Stream file, int count)
    {
        // The byte limit and exact record count have already been checked.
        // Read whole batches directly into the final interleaved mesh.
        var builder = new Mesh.Builder(count);
        byte[] buffer = new byte[RecordBytes * Math.Min(count, 1024)];
        while (count > 0)
        {
            int batch = Math.Min(count, 1024);
            var bytes = buffer.AsSpan(0, batch * RecordBytes);
            file.ReadExactly(bytes);
            while (!bytes.IsEmpty)
            {
                ReadPoint(bytes); // Validate the supplied normal.
                builder.Add(ReadPoint(bytes[12..]), ReadPoint(bytes[24..]), ReadPoint(bytes[36..]));
                bytes = bytes[RecordBytes..]; // Skip vendor-specific attribute bits.
            }
            count -= batch;
        }
        return builder.Build();
    }

    private static Vector3 ReadPoint(ReadOnlySpan<byte> bytes) =>
        new(Finite(BinaryPrimitives.ReadSingleLittleEndian(bytes)),
            Finite(BinaryPrimitives.ReadSingleLittleEndian(bytes[4..])),
            Finite(BinaryPrimitives.ReadSingleLittleEndian(bytes[8..])));

    private static float Finite(float value) => float.IsFinite(value)
        ? value : throw new InvalidDataException("STL coordinates and normals must be finite.");

    // Fixed scratch space keeps a malformed token or a very long line from
    // causing an unbounded allocation. Facets may span arbitrary whitespace.
    private sealed class Tokens(TextReader input)
    {
        private readonly char[] token = new char[128];

        public bool More
        {
            get
            {
                while (input.Peek() is ' ' or '\t' or '\r' or '\n')
                    input.Read();
                return input.Peek() >= 0;
            }
        }

        public void SkipName()
        {
            while (input.Peek() is not (-1 or '\n' or '\r'))
                input.Read();
        }

        public ReadOnlySpan<char> Next()
        {
            if (!More)
                throw new InvalidDataException("Incomplete ASCII STL.");
            int length = 0;
            while (input.Peek() is not (-1 or ' ' or '\t' or '\r' or '\n'))
            {
                if (length == token.Length)
                    throw new InvalidDataException("Invalid STL token.");
                token[length++] = (char)input.Read();
            }
            return token.AsSpan(0, length);
        }

        public void Expect(string word)
        {
            if (!Next().Equals(word, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Invalid ASCII STL. Expected '{word}'.");
        }

        private float Number() => float.TryParse(Next(), NumberStyles.Float,
            CultureInfo.InvariantCulture, out float value)
            ? Finite(value) : throw new InvalidDataException("Invalid ASCII STL number.");

        public Vector3 Point() => new(Number(), Number(), Number());

        public Vector3 Vertex()
        {
            Expect("vertex");
            return Point();
        }
    }
}
