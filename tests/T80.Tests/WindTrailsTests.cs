using T80.Weather;
using Xunit;

namespace T80.Tests;

public sealed class WindTrailsTests
{
    private static GfsGrid Wind(float u, float v)
    {
        static float[] Uniform(float n) => Enumerable.Repeat(n, GfsGrid.Count).ToArray();
        return new(DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, Uniform(u), Uniform(v), Uniform(273), Uniform(100000));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PausedTrailsStayAttachedToTheirGeographicLocations(bool local)
    {
        var map = new WeatherMap(0, 0);
        map.Center(0, 0, local);
        const int width = 472, height = 560;
        map.Place(width, height);
        using var font = new VgaSurface(new Size(width, height), 1);
        var field = new WeatherField();
        var grid = Wind(6, 1);
        int[] Trace()
        {
            field.Draw(font, new(Point.Empty, font.Size), map, WeatherLayer.Wind, grid, null, true);
            return font.Pixels.ToArray().Zip(map.BasePixels(), (color, land) => (color & 255) - (land & 255)).ToArray();
        }
        var original = Trace();
        Assert.Contains(original, n => n > 40);
        map.Drag(4, 0);
        var shifted = Trace();
        // Compare an interior patch near the equator. Central features of
        // the orthographic projection track the mouse to subpixel precision.
        long energy = 0, difference = 0;
        for (int y = height / 2 - 85; y < height / 2 + 85; y++)
        for (int x = width / 2 - 85; x < width / 2 + 85; x++)
        {
            int i = y * width + x;
            energy += original[i];
            difference += Math.Abs(original[i] - shifted[i + 4]);
        }
        Assert.True(energy > 0 && difference < energy * (local ? .05 : .42),
            $"Moving the camera changed {difference} of {energy} intensity units");
        map.Drag(-4, 0);
        var restored = Trace();
        Assert.Equal(original, restored);
    }

    [Fact]
    public void NewFieldsAndInterruptedTurnsStartFromTheCurrentWind()
    {
        var map = new WeatherMap(59, 18);
        map.Place(320, 320);
        map.Center(59, 18, true);
        using var font = new VgaSurface(new Size(320, 320), 1);
        var field = new WeatherField();
        var east = Wind(6, 0);
        var north = Wind(0, 6);
        var west = Wind(-6, 0);
        int[] Draw(GfsGrid grid, long tick)
        {
            field.Draw(font, new(Point.Empty, font.Size), map, WeatherLayer.Wind, grid, null, true, tick);
            return font.Pixels.ToArray();
        }
        var original = Draw(east, 100);
        Assert.Equal(original, Draw(north, 200));
        Assert.True(field.Transitioning);
        var turning = Draw(north, 500);
        Assert.False(original.SequenceEqual(turning));
        Assert.Equal(turning, Draw(west, 500));
        var complete = Draw(west, 1200);
        Assert.False(field.Transitioning);
        Assert.False(turning.SequenceEqual(complete));
        field = new WeatherField();
        Assert.Equal(complete, Draw(west, 1200));
    }
}
