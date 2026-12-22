using System.Globalization;
using DotCL;
using MathNet.Numerics.IntegralTransforms;
using MathNet.Numerics.LinearAlgebra;
using MathNet.Numerics.LinearAlgebra.Double;
using MathNet.Numerics.LinearAlgebra.Factorization;
using static DotCL.DotclHost;
using Complex = System.Numerics.Complex;

namespace T80.Lisp;

// Keep arrays on the worker side of the process boundary. Lisp submits
// complete vectors to the kernels and receives ordinary Lisp arrays back.
internal static class Numerics
{
    internal const int Limit = 1 << 20;
    private const double Epsilon = 2.2204460492503131e-16;

    internal static void Install()
    {
        Register("%matrix", a => MatrixValue(Matrix(a[0])));
        Register("%matrix-rows", a => Rows(Matrix(a[0])));
        Register("%transpose", a => MatrixValue(Matrix(a[0]).Transpose()));
        Register("%matmul", a => Multiply(Matrix(a[0]), a[1]));
        Register("%determinant", a => Finite(Square(a[0]).Determinant()));
        Register("%solve", a => Solve(Square(a[0]), Samples(a[1])));
        Register("%matrix-inverse", a => Invert(Square(a[0])));
        Register("%least-squares", a => Solve(Matrix(a[0]), Samples(a[1])));
        Register("%linear-regression", a => Regression(Samples(a[0]), Samples(a[1])));
        Register("%polyfit", a => Polyfit(Samples(a[0]), Samples(a[1]), ViSearch.Index(a[2])));
        Register("%polyval", a => Polyval(Samples(a[0]), a[1]));
        Register("%read-wave", a => WaveInput.Read((string)a[0]!));
        Register("%convolve", a => Convolve(Samples(a[0]), Samples(a[1])));
        Register("%biquad", a => Biquad(Samples(a[0]), Samples(a[1])));
        Register("%signal-stats", a => Statistics(a[0], ViSearch.Index(a[1]), ViSearch.Index(a[2])));
        Register("%fft", a => FourierTransform(a[0], Convert.ToInt32(a[1]) != 0));
        Register("%spectrum", a => Spectrum(Samples(a[0]), Real(a[1]), (string)a[2]!,
            Convert.ToInt32(a[3]) != 0, Convert.ToInt32(a[4]) != 0));
    }

    private static double Finite(double x) => double.IsFinite(x) ? x :
        throw new ArgumentException("Expected a finite double.");

    internal static double Real(object? x) => Finite(x switch
    {
        int or long or float or double => Convert.ToDouble(x, CultureInfo.InvariantCulture),
        Fixnum v => v.Value,
        Bignum v => (double)v.Value,
        DoubleFloat v => v.Value,
        SingleFloat v => v.Value,
        Ratio v => Convert.ToDouble(ToClr(v), CultureInfo.InvariantCulture),
        _ => throw new ArgumentException("Expected a real number.")
    });

    internal static bool IsSequence(object? x) => x is Cons or LispVector or null or Nil;

    private static T[] Read<T>(object? input, Func<object?, T> convert, int limit = Limit)
    {
        if (input is LispVector v)
        {
            if (v.Rank != 1 || v.Length < 1 || v.Length > limit)
                throw new ArgumentException("Invalid vector dimensions.");
            var values = new T[v.Length];
            for (int i = 0; i < v.Length; i++) values[i] = convert(v[i]);
            return values;
        }
        var result = new List<T>();
        while (input is Cons cell)
        {
            if (result.Count >= limit) throw new ArgumentException("Sequence too long.");
            result.Add(convert(cell.Car));
            input = cell.Cdr;
        }
        if (input is not (null or Nil) || result.Count == 0)
            throw new ArgumentException("Expected a non-empty list or vector.");
        return result.ToArray();
    }

    internal static double[] Samples(object? xs) => Read(xs, Real);
    internal static LispVector Vector(double[] values) =>
        new(Array.ConvertAll<double, LispObject>(values, v => new DoubleFloat(Finite(v))));

    private static void Dimensions(int rows, int columns)
    {
        if (rows < 1 || columns < 1 || (long)rows * columns > Limit)
            throw new ArgumentException("Expected a non-empty matrix up to 1048576 elements.");
    }

    private static DenseMatrix Matrix(object? input)
    {
        if (input is LispVector { Rank: 2 } v)
        {
            int m = v.Dimensions[0], n = v.Dimensions[1];
            Dimensions(m, n);
            return DenseMatrix.Create(m, n, (i, j) => Real(v[i * n + j]));
        }
        int width = 0, count = 0;
        var rows = Read(input, row =>
        {
            var values = Read(row, Real, width == 0 ? Limit : width);
            if (width == 0) width = values.Length;
            if (values.Length != width) throw new ArgumentException("Ragged matrix.");
            Dimensions(++count, width);
            return values;
        });
        return DenseMatrix.OfRowArrays(rows);
    }

    private static DenseMatrix Square(object? input)
    {
        var matrix = Matrix(input);
        return matrix.RowCount == matrix.ColumnCount ? matrix :
            throw new ArgumentException("Expected a square matrix.");
    }

    private static LispVector Rows(Matrix<double> a)
    {
        var rows = new LispObject[a.RowCount];
        for (int i = 0; i < rows.Length; i++) rows[i] = Vector(a.Row(i).ToArray());
        return new LispVector(rows);
    }

    private static LispVector MatrixValue(Matrix<double> a)
    {
        var cells = new LispObject[a.RowCount * a.ColumnCount];
        for (int i = 0; i < a.RowCount; i++)
            for (int j = 0; j < a.ColumnCount; j++)
                cells[i * a.ColumnCount + j] = new DoubleFloat(Finite(a[i, j]));
        return new LispVector(cells, [a.RowCount, a.ColumnCount], "T");
    }

    private static LispVector Multiply(DenseMatrix left, object? right)
    {
        bool table = right switch
        {
            LispVector v => v.Rank == 2 || v.Length > 0 && IsSequence(v[0]),
            Cons row => IsSequence(row.Car),
            _ => false
        };
        if (!table)
        {
            var b = Samples(right);
            if (left.ColumnCount != b.Length) throw new ArgumentException("Incompatible matrix and vector.");
            return Vector((left * new DenseVector(b)).ToArray());
        }
        var other = Matrix(right);
        if (left.ColumnCount != other.RowCount) throw new ArgumentException("Incompatible matrices.");
        Dimensions(left.RowCount, other.ColumnCount);
        return MatrixValue(left * other);
    }

    // Normalize each column before QR so differences in physical units
    // do not decide whether a design has independent columns.
    private static QR<double> Factor(DenseMatrix a, out double[] scales)
    {
        if (a.RowCount < a.ColumnCount) throw new ArgumentException("Underdetermined system.");
        scales = new double[a.ColumnCount];
        for (int j = 0; j < a.ColumnCount; j++)
        {
            double scale = 0;
            for (int i = 0; i < a.RowCount; i++) scale = Math.Max(scale, Math.Abs(a[i, j]));
            if (scale == 0) throw new ArgumentException("Rank deficient matrix.");
            scales[j] = scale;
            for (int i = 0; i < a.RowCount; i++) a[i, j] /= scale;
        }
        var qr = a.QR(QRMethod.Thin);
        var r = qr.R;
        double tolerance = Epsilon * a.RowCount * r.Diagonal().AbsoluteMaximum();
        for (int i = 0; i < a.ColumnCount; i++)
            if (!(Math.Abs(r[i, i]) > tolerance)) throw new ArgumentException("Rank deficient matrix.");
        return qr;
    }

    private static LispVector Solve(DenseMatrix a, double[] b)
    {
        if (a.RowCount != b.Length) throw new ArgumentException("One value per equation required.");
        var solution = Factor(a, out var scales).Solve(new DenseVector(b)).ToArray();
        for (int i = 0; i < solution.Length; i++) solution[i] /= scales[i];
        return Vector(solution);
    }

    private static LispVector Invert(DenseMatrix a)
    {
        var inverse = Factor(a, out var scales).Solve(DenseMatrix.CreateIdentity(a.RowCount));
        for (int i = 0; i < a.RowCount; i++)
            for (int j = 0; j < a.ColumnCount; j++) inverse[i, j] /= scales[i];
        return MatrixValue(inverse);
    }

    private static LispVector Polyfit(double[] x, double[] y, int degree)
    {
        if (x.Length != y.Length || degree < 0 || degree >= x.Length || degree > 64)
            throw new ArgumentException("Expected equal-length samples and a degree from 0 to min(64, N-1).");
        Dimensions(x.Length, degree + 1);
        var design = new DenseMatrix(x.Length, degree + 1);
        for (int i = 0; i < x.Length; i++)
        {
            design[i, 0] = 1;
            for (int j = 1; j <= degree; j++) design[i, j] = Finite(x[i] * design[i, j - 1]);
        }
        return Solve(design, y);
    }

    private static object Polyval(double[] coefficients, object? x)
    {
        double Evaluate(double at)
        {
            double result = coefficients[^1];
            for (int i = coefficients.Length - 2; i >= 0; i--)
                result = Math.FusedMultiplyAdd(result, at, coefficients[i]);
            return Finite(result);
        }
        if (!IsSequence(x)) return Evaluate(Real(x));
        var points = Samples(x);
        if ((long)points.Length * coefficients.Length > 100_000_000)
            throw new ArgumentException("Too many polynomial terms.");
        for (int i = 0; i < points.Length; i++) points[i] = Evaluate(points[i]);
        return Vector(points);
    }

    private static LispVector Regression(double[] x, double[] y)
    {
        if (x.Length != y.Length || x.Length < 2)
            throw new ArgumentException("Expected at least two paired samples.");
        // Translate before computing means, especially for timestamp axes.
        double x0 = x[0], y0 = y[0];
        double mx = 0, my = 0;
        for (int i = 0; i < x.Length; i++)
        {
            x[i] = Finite(x[i] - x0);
            y[i] = Finite(y[i] - y0);
            mx += (x[i] - mx) / (i + 1);
            my += (y[i] - my) / (i + 1);
        }
        double xx = 0, xy = 0, yy = 0;
        for (int i = 0; i < x.Length; i++)
        {
            double u = x[i] - mx, v = y[i] - my;
            xx += u * u;
            xy += u * v;
            yy += v * v;
        }
        if (xx == 0) throw new ArgumentException("Regression needs distinct X values.");
        double slope = Finite(xy / Finite(xx));
        double intercept = Finite(Math.FusedMultiplyAdd(-slope, x0, y0) + (my - slope * mx));
        double squared = 0;
        for (int i = 0; i < x.Length; i++)
        {
            double trend = Math.FusedMultiplyAdd(slope, x[i] - mx, my);
            x[i] = y0 + trend;
            y[i] -= trend;
            squared += y[i] * y[i];
        }
        return new LispVector([new DoubleFloat(intercept), new DoubleFloat(slope),
            yy == 0 ? Nil.Instance : new DoubleFloat(Finite(1 - squared / Finite(yy))), Vector(x), Vector(y)]);
    }

    private static void Transform(Complex[] data, bool inverse)
    {
        if (data.Length > 1)
        {
            if (inverse) Fourier.Inverse(data, FourierOptions.Matlab);
            else Fourier.Forward(data, FourierOptions.Matlab);
        }
    }

    private static LispVector FourierTransform(object? input, bool inverse)
    {
        var data = Read(input, item => item switch
        {
            DoubleComplex z => new Complex(Finite(z.RealValue), Finite(z.ImagValue)),
            BoxedComplex z => new Complex(Real(z.Real), Real(z.Imaginary)),
            _ => new Complex(Real(item), 0)
        });
        Transform(data, inverse);
        return new LispVector(Array.ConvertAll<Complex, LispObject>(data, z =>
            new DoubleComplex(Finite(z.Real), Finite(z.Imaginary))));
    }

    // Linear convolution. Keep both ends, including the final overlap sample.
    private static LispVector Convolve(double[] x, double[] h)
    {
        int count = x.Length + h.Length - 1;
        if (count > Limit) throw new ArgumentException("Convolution exceeds the vector limit.");
        int n = (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)count);
        Complex[] a = new Complex[n], b = new Complex[n];
        for (int i = 0; i < x.Length; i++) a[i] = x[i];
        for (int i = 0; i < h.Length; i++) b[i] = h[i];
        Transform(a, false);
        Transform(b, false);
        for (int i = 0; i < n; i++) a[i] *= b[i];
        Transform(a, true);
        var result = new double[count];
        for (int i = 0; i < count; i++) result[i] = a[i].Real;
        return Vector(result);
    }

    // Positive feedback convention. Strict Schur stability for z^2 - a1 z - a2.
    private static LispVector Biquad(double[] x, double[] c)
    {
        if (c.Length != 5 || Math.Abs(c[4]) >= 1 || Math.Abs(c[3]) >= 1 - c[4])
            throw new ArgumentException("Expected a stable biquad (b0 b1 b2 a1 a2).");
        double s1 = 0, s2 = 0;
        for (int i = 0; i < x.Length; i++)
        {
            double u = x[i], y = c[0] * u + s1;
            s1 = c[1] * u + c[3] * y + s2;
            s2 = c[2] * u + c[4] * y;
            x[i] = y;
        }
        return Vector(x);
    }

    private static LispVector Statistics(object? input, int start, int end)
    {
        if (input is not LispVector v || v.Rank != 1 || v.Length > Limit ||
            start < 0 || start >= end || end > v.Length)
            throw new ArgumentException("Expected a nonempty interval in a real vector.");
        int at = start;
        double energy = 0, peak = 0;
        for (int i = start; i < end; i++)
        {
            double y = Math.Abs(Real(v[i]));
            energy += y * y;
            if (y > peak) { peak = y; at = i; }
        }
        return new LispVector([new DoubleFloat(Finite(energy)), new DoubleFloat(peak), Fixnum.Make(at)]);
    }

    internal static LispVector Bandpass(object? input, int rate, int selectionCount, double low, double high)
    {
        if (low < 0 || low > high || high > rate / 2d)
            throw new ArgumentException("Expected a band from zero to the Nyquist frequency.");
        var data = Read(input, x => new Complex(Real(x), 0), Math.Max(Limit, selectionCount));
        Transform(data, false);
        // A real signal has matching positive and negative frequency bins.
        // Include DC and the unique Nyquist bin only if they lie in the band.
        for (int i = 0; i < data.Length; i++)
        {
            double hz = Math.Min(i, data.Length - i) * (double)rate / data.Length;
            if (hz < low || hz > high) data[i] = Complex.Zero;
        }
        Transform(data, true);
        return new LispVector(Array.ConvertAll<Complex, LispObject>(data, z => new DoubleFloat(Finite(z.Real))));
    }

    private static LispVector Spectrum(double[] samples, double rate, string window, bool db, bool plot)
    {
        int n = samples.Length;
        if (n < 2 || rate <= 0) throw new ArgumentException("Expected two or more samples and a positive sample rate.");
        // Periodic windows. Normalize by their sum so an on-bin sinusoid
        // reads in peak units, independent of record length.
        var data = new Complex[n];
        double sum = 0;
        for (int i = 0; i < n; i++)
        {
            double phase = Math.Tau * i / n;
            double w = window switch
            {
                "RECTANGULAR" => 1,
                "HANN" => .5 - .5 * Math.Cos(phase),
                "HAMMING" => .54 - .46 * Math.Cos(phase),
                "BLACKMAN" => .42 - .5 * Math.Cos(phase) + .08 * Math.Cos(2 * phase),
                _ => throw new ArgumentException("Expected :rectangular, :hann, :hamming or :blackman.")
            };
            sum += w;
            data[i] = new Complex(samples[i] * w, 0);
        }
        Transform(data, false);
        int bins = n / 2 + 1;
        int count = plot ? Math.Min(bins, 2049) : bins;
        var magnitudes = new double[count];
        var frequencies = new double[count];
        double Amplitude(int i) => Finite(data[i].Magnitude / sum * (i == 0 || 2 * i == n ? 1 : 2));

        // Keep the strongest *actual* bin in each display interval. Reserve
        // both endpoints. The data API always returns the full resolution.
        int Boundary(int i) => 1 + (int)((long)(i - 1) * (bins - 2) / (count - 2));
        for (int i = 0; i < count; i++)
        {
            int best = i, end = i + 1;
            if (count < bins)
            {
                best = i == 0 ? 0 : Boundary(i);
                end = i == 0 ? 1 : i == count - 1 ? bins : Boundary(i + 1);
            }
            double peak = Amplitude(best);
            for (int j = best + 1; j < end; j++)
            {
                double amp = Amplitude(j);
                if (amp > peak) { best = j; peak = amp; }
            }
            frequencies[i] = rate * ((double)best / n);
            magnitudes[i] = db ? 20 * Math.Log10(Math.Max(1e-8, peak)) : peak;
        }
        return new LispVector([Vector(magnitudes), Vector(frequencies)]);
    }
}
