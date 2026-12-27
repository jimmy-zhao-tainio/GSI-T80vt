using System.Globalization;

namespace T80.Audio;

// Visual gain belongs to the source, never to the recording or signal path.
internal sealed class ListenGains(string? directory)
{
    internal static ListenGains Local() => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GSI-T80vt"));

    private readonly Dictionary<ListenSource,double> levels = new();
    private string FileName(ListenSource source) =>
        Path.Combine(directory!, "listen-gain-" + source.ToString().ToLowerInvariant());

    internal double Read(ListenSource source)
    {
        if (levels.TryGetValue(source, out double db)) return db;
        double fallback = source == ListenSource.Sweep ? 36 : 0;
        if (directory == null || source == ListenSource.Demo) return fallback;
        try
        {
            var path = FileName(source);
            if (File.Exists(path) && double.TryParse(File.ReadAllText(path), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out db) && db is >= -60 and <= 60)
                return levels[source] = db;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return fallback;
    }

    internal void Remember(ListenSource source, double db)
    {
        if (source == ListenSource.Demo) return;
        levels[source] = db;
        if (directory == null) return;
        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(FileName(source), db.ToString(CultureInfo.InvariantCulture));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Keep the gain for this session on a read-only profile.
        }
    }
}
