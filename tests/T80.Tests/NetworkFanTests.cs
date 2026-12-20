using System.Numerics;
using T80.Lisp;
using Xunit;

namespace T80.Tests;

public sealed class NetworkFanTests
{
    [Theory]
    [InlineData("")]
    [InlineData("Exchange")]
    public void AdjacentHubsKeepTheirDirectSatellitesAndRespectGroupBoundaries(string group)
    {
        var nodes = Enumerable.Range(0, 8).Select(i =>
            new NetworkNode(i.ToString(), "", i == 6 ? "Other" : i == 7 ? "" : group, 1)).ToArray();
        NetworkLink[] links = [
            new(0, 1, 1), new(0, 2, 1), new(3, 0, 1), new(1, 4, 1),
            new(5, 1, 1), new(7, 1, 1), new(1, 7, 1)
        ];
        if (group.Length > 0) links = [.. links, new(0, 6, 1)];
        var positions = new Vector2[8];
        var parent = NetworkFan.Arrange(new(nodes, links), positions, 1.8f);
        Assert.Equal(new[] { 0, 1, 0, 0, 1, 1, 6, 1 }, parent);
        Assert.Equal(nodes.Length, positions.Distinct().Count());

        var reversed = new Vector2[8];
        NetworkFan.Arrange(new(nodes.Reverse().ToArray(),
            links.Reverse().Select(e => new NetworkLink(7 - e.To, 7 - e.From, e.Weight)).ToArray()), reversed, 1.8f);
        Assert.Equal(positions, reversed.Reverse().ToArray());
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(4096, false)]
    [InlineData(4096, true)]
    public void IsolatesAndLargeSingleStarsHaveDistinctFinitePositions(int count, bool star)
    {
        var nodes = Enumerable.Range(0, count).Select(i => new NetworkNode(i.ToString(), "", "", 1)).ToArray();
        NetworkLink[] links = star
            ? Enumerable.Range(1, count - 1).Select(i => new NetworkLink(i, 0, 1)).ToArray() : [];
        var positions = new Vector2[count];
        var parent = NetworkFan.Arrange(new(nodes, links), positions, 1);
        Assert.Equal(count, positions.Distinct().Count());
        Assert.Equal(count, parent.Length);
        for (int i = 0; i < count; i++)
        {
            Assert.Equal(star ? 0 : i, parent[i]);
            Assert.True(float.IsFinite(positions[i].LengthSquared()));
        }
    }
}
