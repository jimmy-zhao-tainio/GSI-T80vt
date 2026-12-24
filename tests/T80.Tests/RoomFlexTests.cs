using System.Globalization;
using System.Text;
using System.Xml.Linq;
using T80.Lisp;
using Xunit;

namespace T80.Tests;

public sealed class RoomFlexTests
{
    // Deliberately swap the sub assignments and give the outputs non-ASCII labels.
    // The active high/low-pass stages here come from a bilinear transform of
    // the two Butterworth pole pairs, independent of the importer's formulas.
    private static XElement Fixture()
    {
        var root = new XElement("setting", new XAttribute("defn", "2.0"),
            new XElement("timestamp", "1"), new XElement("lastsaved", "2"), new XElement("dspversion", "115"));
        static string Hex(double d) => BitConverter.SingleToUInt32Bits((float)d).ToString("x8");
        void Item(string name, int addr, int status) =>
            root.Add(new XElement("item", new XAttribute("name", name + "_status"), new XAttribute("addr", addr),
                new XElement("dec", status), new XElement("hex", status.ToString("x8"))));
        void Filter(string name, int addr, string type, bool enabled)
        {
            double[] coeff = [1, 0, 0, 0, 0];
            if (type != "PK")
            {
                double k = Math.Tan(Math.PI / 600);
                double[] Section(double damping)
                {
                    double a = 1 / (1 + damping * k + k * k);
                    double b = type == "BWLPF_4" ? k * k * a : a;
                    return [b, (type == "BWLPF_4" ? 2 : -2) * b, b, 2 * a * (1 - k * k), -a * (1 - damping * k + k * k)];
                }
                coeff = [.. Section(Math.Sqrt(2 + Math.Sqrt(2))), .. Section(Math.Sqrt(2 - Math.Sqrt(2))), .. coeff, .. coeff];
            }
            root.Add(new XElement("filter", new XAttribute("name", name), new XAttribute("addr", addr),
                new XElement("freq", 80), new XElement("q", 1), new XElement("boost", 0), new XElement("type", type),
                new XElement("bypass", enabled ? 0 : 1),
                new XElement("dec", string.Join(",", coeff.Select(v => v.ToString("R", CultureInfo.InvariantCulture)))),
                new XElement("hex", string.Join(",", coeff.Select(Hex)))));
        }
        for (int i = 0; i < 8; i++)
        {
            Item($"BM_DGain_{i + 1}", 40 + i, i < 2 ? 2 : 1);
            for (int j = 0; j < 8; j++)
                Item($"Out_Mixer_{i}_{j}", 592 + i * 8 + j, i < 2 && (i == j || i + j == 3) ? 2 : 1);
        }
        for (int i = 1; i <= 9; i++)
            for (int j = 1; j <= 8; j++)
                Item($"BM_Mixer_{i}_{j}", 56 + 8 * (i - 1) + j - 1, i == j && i <= 2 ? 2 : 1);
        for (int i = 0; i < 4; i++)
        {
            int addr = 824 + i * 104;
            root.Add(new XElement("label", new XAttribute("name", $"Output{i + 1}"), new XAttribute("text", $"Ö {i + 1}")));
            Item($"DGain_{9 + i}_0", addr, 2);
            Item($"COMP_{9 + i}_0", addr + 1, 3);
            root.Add(new XElement("item", new XAttribute("name", $"DGain_{9 + i}_0"), new XAttribute("addr", addr + 2),
                new XElement("dec", i), new XElement("hex", Hex(i))));
            for (int j = 0; j < 10; j++) Filter($"PEQ_{9 + i}_{j + 1}", addr + 14 + j * 5, "PK", j == 1);
            Filter($"BPF_{9 + i}_1", addr + 64, "BWLPF_4", i >= 2);
            Filter($"BPF_{9 + i}_5", addr + 84, "BWHPF_4", i < 2);
        }
        root.Add(new XElement("link"));
        return root;
    }

    private static XElement Named(XElement root, string key) =>
        root.Elements().Single(e => (string?)e.Attribute("name") == key);

    [Fact]
    public async Task SilentSurveyChecksTransfersRetakesAndOfflineResume()
    {
        static string TestPath([System.Runtime.CompilerServices.CallerFilePath] string file = "") =>
            Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "..", "room-flex.lisp"));

        var folder = Directory.CreateTempSubdirectory("Room wizard ");
        using var image = new LispSession();
        try
        {
            string d = folder.FullName.Replace('\\', '/');
            File.WriteAllText($"{d}/input.xml", Fixture().ToString(), Encoding.UTF8);
            var file = TestPath();
            var result = await image.Ask(new("eval", File.ReadAllText(file) + $$"""

                (studio::flex-fixture "{{d}}/session" "{{d}}/input.xml")
                """, Directory: Path.GetDirectoryName(file)!.Replace('\\', '/') + "/"))
                .WaitAsync(TimeSpan.FromSeconds(110));
            Assert.Null(result.Error);
            Assert.Equal("(:PASSED 11 4)", result.Value);
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public async Task MapsByInputPreservesUntouchedBytesAndChecksTheReExport()
    {
        var folder = Directory.CreateTempSubdirectory("Room Flex ");
        using var image = new LispSession();
        try
        {
            string d = folder.FullName.Replace('\\', '/');
            var preset = Fixture();
            const string first = """#(#("PK" 38 -7 3.7d0) #("APF" 50 0 1.8d0))""";
            const string second = """#(#("PK" 44 -4 5))""";
            Task<Reply> Ask(string form) => image.Ask(new("eval", form)).WaitAsync(TimeSpan.FromSeconds(60));
            File.WriteAllText($"{d}/input.xml", preset.ToString(), Encoding.UTF8);
            var result = await Ask($$"""
                (let* ((original "{{d}}/input.xml") (copy "{{d}}/saved.xml") (new "{{d}}/new.xml")
                       (info (%room-flex-info original)))
                  (%room-flex-copy original copy)
                  (%room-flex-copy original copy)
                  (%room-flex-write copy "{{d}}/bypass.xml" #() #())
                  (%room-flex-write copy "{{d}}/bypass.xml" #() #())
                  (%room-flex-write copy new {{first}} {{second}})
                  (if (and (equal (%room-flex-identity copy) (%room-flex-identity original))
                           (equalp (aref info 0) #(1 4 "Ö 1" "Ö 4" 0 3 "BWHPF_4" 80 "BWLPF_4" 80))
                           (equalp (%room-flex-banks new) (vector {{first}} {{second}})))
                      1 0))
                """);
            Assert.Null(result.Error);
            Assert.Equal("1", result.Value);
            Assert.Equal(File.ReadAllBytes($"{d}/input.xml"), File.ReadAllBytes($"{d}/saved.xml"));
            foreach (int i in new[] { 11, 12 }) Named(preset, $"PEQ_{i}_2").Element("bypass")!.Value = "1";
            File.WriteAllText($"{d}/expected.xml", preset.ToString(), Encoding.UTF8);
            Assert.Equal(File.ReadAllBytes($"{d}/expected.xml"), File.ReadAllBytes($"{d}/bypass.xml"));

            var updated = XElement.Load($"{d}/new.xml");
            Assert.Equal("3f7fdb91,bfffbd58,3f7fa0be,3fffbd58,bf7f7c4f", Named(updated, "PEQ_12_1").Element("hex")!.Value);
            Assert.Equal("3f7f1223,bfff87ab,3f800000,3fff87ab,bf7f1223", Named(updated, "PEQ_12_10").Element("hex")!.Value);
            Assert.Equal("1", Named(updated, "PEQ_11_10").Element("bypass")!.Value);
            Assert.Equal("0", Named(updated, "PEQ_9_2").Element("bypass")!.Value);
            Assert.NotNull((await Ask($"(%room-flex-write \"{d}/input.xml\" \"{d}/new.xml\" #() #())")).Error);
            Assert.NotNull((await Ask($"(%room-flex-copy \"{d}/new.xml\" \"{d}/saved.xml\")")).Error);

            updated.Element("timestamp")!.Value = "42";
            Named(updated, "PEQ_12_1").Element("boost")!.Value = "-7.0";
            updated.Save($"{d}/check.xml");
            string verify = $"(%room-flex-verify \"{d}/new.xml\" \"{d}/check.xml\")";
            Assert.Equal((updated.Elements().Count() - 2).ToString(CultureInfo.InvariantCulture), (await Ask(verify)).Value);
            Named(updated, "PEQ_12_10").Element("hex")!.Value = "00000000";
            updated.Save($"{d}/check.xml");
            Assert.NotNull((await Ask(verify)).Error);
            Assert.NotNull((await Ask($"(%room-flex-banks \"{d}/check.xml\")")).Error);
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public async Task RefusesInvalidFiltersAmbiguousRoutingOrUnprotectedMainsBeforeCreatingAnything()
    {
        using var image = new LispSession();
        var folder = Directory.CreateTempSubdirectory("Room Flex ");
        try
        {
            string d = folder.FullName.Replace('\\', '/');
            async Task Reject(XElement source, string bank = "#()")
            {
                source.Save($"{d}/in.xml");
                var reply = await image.Ask(new("eval", $"(%room-flex-write \"{d}/in.xml\" \"{d}/out.xml\" {bank} #())"))
                    .WaitAsync(TimeSpan.FromSeconds(60));
                Assert.NotNull(reply.Error);
                Assert.False(File.Exists($"{d}/out.xml"));
            }
            await Reject(Fixture(), """#(#("PK" 42 7 3))""");
            await Reject(Fixture(), """#(#("APF" 40 0 2) #("APF" 90 0 3))""");
            var cross = Fixture();
            Named(cross, "Out_Mixer_1_3_status").Element("dec")!.Value = "2";
            Named(cross, "Out_Mixer_1_3_status").Element("hex")!.Value = "00000002";
            await Reject(cross);
            var unsafeMain = Fixture();
            Named(unsafeMain, "BPF_10_5").Element("bypass")!.Value = "1";
            await Reject(unsafeMain);
            var malformed = Fixture();
            malformed.Add(new XElement(Named(malformed, "DGain_9_0")));
            await Reject(malformed);
        }
        finally { folder.Delete(true); }
    }
}
