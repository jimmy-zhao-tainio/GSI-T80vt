using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using T80.Dml;
using Xunit;

namespace T80.Tests;

public class DefinitionTests
{
    private const string Example = """
        <dml version="1" name="qualification">
          <signal name="duration" unit="ms" />
          <signal name="reference" unit="ms" />
          <watch name="slow" left="duration" op="gt" right="reference" factor="1.2" offset="10" consecutive="3" />
          <watch name="timeout" left="duration" op="ge" offset="250" />
        </dml>
        """;

    [Fact]
    public void RoundTripAndIdAreInvariantUnderCommaDecimalCulture()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("sv-SE");
            string expected = Example.ReplaceLineEndings("\n") + "\n";
            var d = Definition.Parse(Example.Replace("1.2", "1.20").Replace("<dml", "<!-- example --><dml"));
            Assert.Equal(expected, d.ToXml());
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(expected))), d.Id);
            var copy = Definition.Parse(d.ToXml());
            Assert.Equal(d.Id, copy.Id);
            Assert.Equal(new Watch("timeout", "duration", "ge", null, 1, 250, 1), copy.Watches[1]);
            Assert.False(copy.Watches[0].Test(130, 100));
            Assert.True(copy.Watches[0].Test(131, 100));
            Assert.True(copy.Watches[1].Test(250, double.MaxValue));
            Assert.Throws<NotSupportedException>(() => ((IList<Signal>)d.Signals).Clear());
            Assert.Throws<NotSupportedException>(() => ((IList<Watch>)d.Watches).Clear());
        }
        finally { CultureInfo.CurrentCulture = before; }
    }

    [Fact]
    public void PreservesExtremeDoubleValuesEscapedUnitsAndDeclarationOrder()
    {
        var d = new Definition("test-1", [new("z", "m/s^2&\""), new("a", "m/s^2&\"")],
            [new("z", "Z", "eq", "A", double.Epsilon, double.MaxValue, 1_000_000)]);
        var parsed = Definition.Parse(d.ToXml());
        Assert.Equal(d.Signals.ToArray(), parsed.Signals.ToArray());
        Assert.Equal(d.Watches.Single(), parsed.Watches.Single());
        Assert.Equal(d.Id, parsed.Id);
        Assert.NotEqual(d.Id, (d with { Signals = d.Signals.Reverse().ToArray() }).Id);
    }

    [Theory]
    [InlineData("gt", false, false, true)]
    [InlineData("ge", false, true, true)]
    [InlineData("lt", true, false, false)]
    [InlineData("le", true, true, false)]
    [InlineData("eq", false, true, false)]
    [InlineData("ne", true, false, true)]
    public void ComparesAtTheExactComputedThreshold(string op, bool below, bool equal, bool above)
    {
        var w = new Watch("a", "v", op, "ref", -2, 5, 1);
        Assert.Equal(below, w.Test(double.BitDecrement(1), 2));
        Assert.Equal(equal, w.Test(1, 2));
        Assert.Equal(above, w.Test(double.BitIncrement(1), 2));
    }

    [Fact]
    public void RejectsNonFiniteInputsAndArithmeticOverflow()
    {
        var w = new Watch("a", "v", "lt", "ref", 2, double.MaxValue, 1);
        Assert.Throws<InvalidDataException>(() => w.Test(double.NaN, 0));
        Assert.Throws<InvalidDataException>(() => w.Test(0, double.PositiveInfinity));
        Assert.Throws<InvalidDataException>(() => w.Test(0, -double.MaxValue));
        Assert.Throws<InvalidDataException>(() => w.Test(0, double.MaxValue / 2));
    }

    [Theory]
    [InlineData("version=\"1\"", "version=\"2\"")]
    [InlineData("qualification", "1.bad")]
    [InlineData("qualification", "påse")]
    [InlineData("name=\"reference\"", "name=\"DURATION\"")]
    [InlineData("timeout", "SLOW")]
    [InlineData("unit=\"ms\"", "unit=\"m s\"")]
    [InlineData("unit=\"ms\"", "unit=\"\"")]
    [InlineData("unit=\"ms\"", "unit=\"µs\"")]
    [InlineData("unit=\"ms\"", "unit=\"1234567890123456789012345\"")]
    [InlineData("name=\"reference\" unit=\"ms\"", "name=\"reference\" unit=\"Ms\"")]
    [InlineData("left=\"duration\"", "left=\"absent\"")]
    [InlineData("right=\"reference\"", "right=\"absent\"")]
    [InlineData("op=\"ge\"", "op=\"GE\"")]
    [InlineData("offset=\"250\"", "")]
    [InlineData("offset=\"250\"", "offset=\"250\" factor=\"1\"")]
    [InlineData("factor=\"1.2\"", "factor=\"1,2\"")]
    [InlineData("1.2", "NaN")]
    [InlineData("1.2", "1e9999")]
    [InlineData("250", "Infinity")]
    [InlineData("consecutive=\"3\"", "consecutive=\"0\"")]
    [InlineData("consecutive=\"3\"", "consecutive=\"1000001\"")]
    [InlineData("consecutive=\"3\"", "consecutive=\"1.5\"")]
    [InlineData("<dml ", "<dml extra=\"1\" ")]
    [InlineData("<signal ", "<signal xmlns:x=\"test\" ")]
    [InlineData("<watch ", "<watch misc=\"1\" ")]
    [InlineData("unit=\"ms\" />", "unit=\"ms\"><extra /></signal>")]
    [InlineData("</dml>", "<signal name=\"late\" unit=\"s\" /></dml>")]
    [InlineData("</dml>", "<extra/></dml>")]
    [InlineData("</dml>", "text</dml>")]
    [InlineData("</dml>", "<?command go?></dml>")]
    [InlineData("</dml>", "")]
    [InlineData("<dml ", "<!DOCTYPE dml SYSTEM 'file:///absent'><dml ")]
    [InlineData("<dml ", "<!DOCTYPE dml [<!ENTITY x 'test'>]><dml ")]
    public void RejectsInvalidXmlOrDefinitions(string from, string to) =>
        Assert.Throws<InvalidDataException>(() => Definition.Parse(Example.Replace(from, to)));

    [Fact]
    public void ConstructorCannotBypassValidationForSerializationOrId()
    {
        var d = Definition.Parse(Example);
        var invalid = new[]
        {
            d with { Name = new string('a', 49) },
            d with { Signals = [] },
            d with { Watches = [] },
            d with { Signals = Enumerable.Range(0, 17).Select(i => new Signal("s" + i, "ms")).ToArray() },
            d with { Watches = Enumerable.Range(0, 17).Select(i => d.Watches[1] with { Name = "w" + i }).ToArray() },
            d with { Watches = [d.Watches[0] with { Offset = double.NaN }] },
            d with { Watches = [d.Watches[1] with { Factor = 2 }] }
        };
        foreach (var bad in invalid)
        {
            Assert.Throws<InvalidDataException>(bad.Validate);
            Assert.Throws<InvalidDataException>(() => bad.ToXml());
            Assert.Throws<InvalidDataException>(() => bad.Id);
        }
    }

    [Fact]
    public void LoadAndParseEnforceUtf8ByteLimitIncludingComments()
    {
        string path = Path.GetTempFileName();
        try
        {
            string atLimit = Example + "<!--é" + new string(' ', 65536 - Encoding.UTF8.GetByteCount(Example) - 9) + "-->";
            File.WriteAllText(path, atLimit);
            Assert.Equal(Definition.Parse(Example).Id, Definition.Load(path).Id);
            File.AppendAllText(path, " ");
            Assert.Throws<InvalidDataException>(() => Definition.Load(path));
            Assert.Throws<InvalidDataException>(() => Definition.Parse(atLimit + " "));
            File.WriteAllBytes(path, [.. Encoding.UTF8.GetBytes(Example + "<!--"), 0xff, .. "-->"u8]);
            Assert.Throws<InvalidDataException>(() => Definition.Load(path));
        }
        finally { File.Delete(path); }
    }
}
