using System.Globalization;
using T80.Acoustics;
using static System.Math;
using static Doorway;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (args.Length > 1 || args.Length == 1 && !args[0].EndsWith(".html", StringComparison.OrdinalIgnoreCase))
    throw new ArgumentException("Supply an optional output .html path");
var model = new Doorway();

static void Check(string name, double observed, double expected, double tolerance)
{
    if (!double.IsFinite(observed) || Abs(observed - expected) > tolerance)
        throw new ArithmeticException($"{name} expected {expected:G12} +/- {tolerance}, got {observed:G12}");
}

// Independent off-axis quadrature in physical heights (see README).
// A check only on the jump would miss an erroneous smooth contribution.
foreach (var (x, offset, expected) in new[]{
    (5.25,-.04,.03703372884),(5.25,.04,-.02796513165),
    (5.25,-.005,.04164867563),(5.25,.005,-.02642671528),
    (4.85,-.04,.00028937134),(4.85,.04,-.00414290801)})
{
    var p = new Metres(x, Boundary(x) + offset, H);
    Check("two-edge pressure (Pa)", model.Twice(p), expected, 2e-8);
}

Console.WriteLine("Isolated screen tip and lower jamb, differences in mPa (above minus below)");
Console.WriteLine("X mm   jamb mm   Y mm          +/- mm       one edge     two edges           sum");
foreach (double jamb in new[] { low, low + .01 })
{
    const double x = 5.30;
    double y = Boundary(x, jamb);
    Check("shift (m)", y - Boundary(x), jamb == low ? 0 : 1d / 55, 1e-12);
    Metres center = new(x, y, H);
    double limit = model.Rim(center, jamb) + model.Twice(center, jamb);
    Check("symmetric limit (Pa)", limit, jamb == low ? .042809664 : .042018458, 2e-8);
    double previous = 1;
    foreach (double eps in new[] { 1e-3, 1e-4, 1e-5, 1e-6 })
    {
        Metres a = new(x, y - eps, H), b = new(x, y + eps, H);
        double g = model.Rim(b, jamb) - model.Rim(a, jamb);
        double left = model.Twice(a, jamb), right = model.Twice(b, jamb);
        double d = right - left;
        Console.WriteLine($"{1000 * x,5} {1000 * jamb,9:F1} {1000 * y,12:F6} {1000 * eps,10:F4} {1000 * g,14:F7} {1000 * d,13:F7} {1000 * (g + d),13:F7}");
        if (Abs(g + d) > .13 * previous) throw new ArithmeticException("Nonconverging crossing");
        previous = Abs(g + d);
        if (eps == 1e-6)
        {
            Check("geometric switch (Pa)", g, jamb == low ? .07315864 : .07222025, 2e-8);
            Check("minus side (Pa)", model.Rim(a, jamb) + left, limit, 1e-7);
            Check("plus side (Pa)", model.Rim(b, jamb) + right, limit, 1e-7);
        }
    }
    Console.WriteLine($"At the boundary   {1000 * limit:F6} mPa");
}

// No arrival at this section of the same line at sample 710.
Metres dark = new(5.60, Boundary(5.60) + 1e-6, H);
Check("causal rim", model.Rim(dark), 0, 0);
Check("causal pair", model.Twice(dark), 0, 0);

double One(Metres p)
{
    var (g, d, b, s) = model.Layers(p);
    return g + d + b + s;
}
Console.WriteLine("Section across both screen rims at +/- 0.0001 mm, mPa");
foreach (var (x, tip, expected) in new[]{(4.85,FarX,-9.16045),(4.85,TipX,6.26605),
                                    (5.25,TipX,68.24305),(5.30,TipX,73.15869)})
{
    double y = Boundary(x, low, tip);
    Metres a = new(x, y - 1e-7, H), b = new(x, y + 1e-7, H);
    double before = One(b) - One(a), after = before + model.Pairs(b, 6) - model.Pairs(a, 6);
    Console.WriteLine($"X {x * 1000:F0} tip {tip * 1000:F0} Y {y * 1000:F4}   {before * 1000:F6} -> {after * 1000:F6}");
    Check("one-edge section (mPa)", before * 1000, expected, .0001);
    Check("two-edge section (mPa)", after * 1000, 0, .0001);
}
foreach (var (y, expected) in new[] { (1.46, .02681586536), (3.8, .06793238046) })
{
    Metres p = new(5.95, y, H);
    Check("MIST shadow", model.Layers(p).specular, 0, 0);
    Check("jamb diffraction (Pa)", One(p) + model.Pairs(p), expected, 1e-8);
}
// Preserve the reflected illumination in the original one-edge study.
// The isolated path checks above cannot detect its omission.
foreach (var (x, y, expected) in new[] {
    (4.596, 3.108, -.27322557150), (4.724, 3.436, -.09321642940),
    (4.740, 1.972, .01332112403), (4.820, 2.356, .04134721762) })
{
    Check("incident reflections (Pa)", model.Layers(new(x, y, H)).reflected, expected, 1e-8);
}
Console.WriteLine("Doorway checks passed.");
if (args.Length == 1) model.Render(args[0], 2);
