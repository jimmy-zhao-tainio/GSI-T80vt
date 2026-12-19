namespace T80.Correlation;

// Shared by the map and headless investigations. No camera, gain controls,
// mutable documents or graphics resources are part of the indexed evidence.
internal sealed record CorrelationSnapshot(Recipe Recipe, SourceIndex X, SourceIndex Y, Gap[] Gaps,
    FeatureScale Across, FeatureScale Down)
{
    internal static CorrelationSnapshot Read(Recipe recipe, CancellationToken token)
    {
        var x = SourceIndex.Read(recipe.X, recipe.Normalize, token);
        var y = recipe.SameSource ? x : SourceIndex.Read(recipe.Y, recipe.Normalize, token);
        var gaps = x.FindGaps(y, recipe.Support, token);
        var (across, down) = FeatureScale.Create(x.Points, y.Points, token);
        return new(recipe, x, y, gaps, across, down);
    }
}
