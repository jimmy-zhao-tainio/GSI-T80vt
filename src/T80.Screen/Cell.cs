namespace T80.Screen;

/// <summary>One grid column. An empty string represents a blank. RGB -1 selects the theme default.</summary>
public readonly record struct Cell(
    string Text, int Foreground = -1, int Background = -1,
    bool Bold = false, bool Underline = false, bool Inverse = false)
{
    /// <summary>The preceding column holds the glyph for both cells.</summary>
    public bool Continuation { get; init; }
}
