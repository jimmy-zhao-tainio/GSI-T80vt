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
    [InlineData(1, 2.4f)]
    [InlineData(1, .45f)]
    [InlineData(3, 1.8f)]
    [InlineData(3, .65f)]
    [InlineData(17, 1.875f)]
    [InlineData(65, 1.8f)]
    public void RingsStayCircularAndSeparateAcrossAspectRatios(int groups, float aspect)
    {
        var nodes = new List<NetworkNode>();
        var links = new List<NetworkLink>();
        var hubs = new List<int>();
        for (int i = 0; i < groups; i++)
        {
            int hub = nodes.Count;
            hubs.Add(hub);
            nodes.Add(new(hub.ToString(), "", i.ToString(), 1));
            // Each group has a different population but only one tier.
            for (int j = 0; j < 24 + i % 17; j++)
            {
                links.Add(new(hub, nodes.Count, 1));
                nodes.Add(new(nodes.Count.ToString(), "", i.ToString(), 1));
            }
        }

        var points = new Vector2[nodes.Count];
        NetworkFan.Arrange(new([.. nodes], [.. links]), points, aspect);
        float Radius(int h) => Vector2.Distance(points[h], points[h + 1]);
        foreach (var link in links)
        {
            float length = Vector2.Distance(points[link.From], points[link.To]);
            Assert.InRange(MathF.Abs(length - Radius(link.From)), 0, 1e-5f);
        }
        foreach (int h in hubs)
        {
            Assert.True(Radius(h) > 0);
            foreach (int k in hubs.Where(k => k < h))
                Assert.True(Vector2.Distance(points[h], points[k]) > Radius(h) + Radius(k));
        }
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
