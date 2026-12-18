using System.Security.Cryptography;
using System.Text;
using FilePath = System.IO.Path;

namespace T80.Vi;

internal sealed partial class Document
{
    // Match UTF-32 before UTF-16 because the LE signatures share a prefix.
    private static readonly Encoding[] SignedEncodings =
    [
        new UTF32Encoding(false, true, true), new UTF32Encoding(true, true, true),
        new UnicodeEncoding(false, true, true), new UnicodeEncoding(true, true, true),
        new UTF8Encoding(true, true)
    ];

    private Encoding encoding = new UTF8Encoding(false, true);
    private byte[]? fingerprint;
    private char newline = 'n'; // n = LF, r = CR, d = CRLF
    internal string? Path { get; private set; }

    internal static Document Open(string path)
    {
        var doc = new Document { Path = FilePath.GetFullPath(path) };
        byte[] bytes;
        try { bytes = File.ReadAllBytes(doc.Path); }
        catch (FileNotFoundException) { return doc; }

        foreach (var encoding in SignedEncodings)
            if (bytes.AsSpan().StartsWith(encoding.Preamble))
            {
                doc.encoding = encoding;
                break;
            }

        string source;
        try { source = doc.encoding.GetString(bytes.AsSpan(doc.encoding.Preamble.Length)); }
        catch (DecoderFallbackException ex)
        {
            throw new InvalidDataException("Invalid text encoding or binary file.", ex);
        }
        if (source.AsSpan().ContainsAnyInRange('\0', '\b') || source.AsSpan().ContainsAnyInRange('\u000e', '\u001f'))
            throw new InvalidDataException("Binary file.");

        var text = Rope.From(Normalize(source));
        doc.current = doc.saved = new State(text, doc.ReadEndings(source, text.Lines - 1));
        doc.fingerprint = SHA256.HashData(bytes);
        return doc;
    }

    private Rope? ReadEndings(ReadOnlySpan<char> source, int count)
    {
        if (!source.Contains('\r')) return null;
        var kinds = new char[count];
        for (int i = 0; i < count; i++)
        {
            source = source[source.IndexOfAny('\n', '\r')..];
            kinds[i] = source[0] == '\n' ? 'n' : source.StartsWith("\r\n") ? 'd' : 'r';
            source = source[(kinds[i] == 'd' ? 2 : 1)..];
        }
        newline = kinds[0];
        return kinds.AsSpan().ContainsAnyExcept(newline) ? Rope.From(new string(kinds)) : null;
    }

    private void Write(Stream stream)
    {
        using var writer = new StreamWriter(stream, encoding, 16 * 1024, leaveOpen: true);
        int line = 0;
        bool afterCr = false;
        for (int offset = 0; offset < Text.Length;)
        {
            var part = Text.Chunk(offset);
            offset += part.Length;
            if (newline != 'n' || current.Endings != null)
            {
                int lf;
                while ((lf = part.IndexOf('\n')) >= 0)
                {
                    writer.Write(part[..lf]);
                    char style = current.Endings?[line] ?? newline;
                    // Deleting the text between CR and LF must not fuse two
                    // separate breaks into one CRLF, even across a leaf seam.
                    if (lf == 0 && afterCr && style == 'n') style = 'd';
                    writer.Write(style == 'd' ? "\r\n" : style == 'r' ? "\r" : "\n");
                    afterCr = style == 'r';
                    part = part[(lf + 1)..];
                    line++;
                }
            }
            writer.Write(part);
            if (!part.IsEmpty) afterCr = false;
        }
    }

    private void Verify(Stream file)
    {
        if (!SHA256.HashData(file).AsSpan().SequenceEqual(fingerprint))
            throw new IOException("File has changed on disk.");
    }

    internal void Save(string? path = null, bool force = false)
    {
        string target = FilePath.GetFullPath(path ?? Path ?? throw new IOException("A file name is required."));
        bool check = !force && fingerprint != null && string.Equals(Path, target, StringComparison.OrdinalIgnoreCase);
        if (check && !Dirty)
        {
            using var original = File.OpenRead(target);
            Verify(original);
            return;
        }

        string temp = FilePath.Combine(FilePath.GetDirectoryName(target)!, FilePath.GetRandomFileName());
        var output = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        byte[] written;
        try
        {
            using (output)
            {
                Write(output);
                output.Flush(flushToDisk: true);
                output.Position = 0;
                written = SHA256.HashData(output);
            }
            if (check)
            {
                // Deny shared writes so two editors cannot both validate the
                // same version. Share delete to allow atomic replacement.
                using var guard = new FileStream(target, FileMode.Open, FileAccess.ReadWrite,
                    FileShare.Read | FileShare.Delete);
                Verify(guard);
                File.Replace(temp, target, null);
            }
            else if (force && File.Exists(target)) File.Replace(temp, target, null);
            else File.Move(temp, target);
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
        Path = target;
        fingerprint = written;
        saved = current;
    }
}
