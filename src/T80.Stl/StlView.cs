using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Numerics;
using System.Runtime.InteropServices;

namespace T80.Stl;

/// <summary>Loading is independent of the UI. Draw and dispose on the painting thread.</summary>
public sealed class StlView : IDisposable
{
    private readonly Mesh mesh;
    private Rasterizer? software;
    private GlRenderer.Model? gpu;
    private Bitmap? frame;
    private int[]? pixels;
    private Quaternion rotation;
    private double zoom, panX, panY;
    private bool dirty, disposed;

    public int TriangleCount => mesh.TriangleCount;
    public bool HardwarePath => gpu != null;
    public string? FallbackReason { get; private set; }

    public static StlView Load(string path) => new(StlReader.Read(path));

    private StlView(Mesh mesh)
    {
        this.mesh = mesh;
        Reset();
    }

    public void Reset()
    {
        rotation = Quaternion.Identity;
        panX = panY = 0;
        zoom = 1;
        dirty = true;
    }

    public void Orbit(int dx, int dy)
    {
        if (dx == 0 && dy == 0) return;
        var drag = Quaternion.CreateFromYawPitchRoll(dx * .008f, dy * .008f, 0);
        rotation = Quaternion.Normalize(drag * rotation);
        dirty = true;
    }

    public void Pan(int dx, int dy)
    {
        panX = Math.Clamp(panX + dx, -1_000_000, 1_000_000);
        panY = Math.Clamp(panY + dy, -1_000_000, 1_000_000);
        dirty = true;
    }

    public void Zoom(double wheelNotches)
    {
        if (!double.IsFinite(wheelNotches)) return;
        zoom = Math.Clamp(zoom * Math.Exp(.10 * wheelNotches), .05, 64);
        dirty = true;
    }

    private (Matrix4x4 View, Matrix4x4 Projection) Camera(Size size)
    {
        // Match o-VT's reference camera. Keep its vertical angle on wider
        // layouts, so adding a column never changes the scale of the object.
        float aspect = (float)size.Width / size.Height;
        float halfAngle = MathF.Tan(40 * MathF.PI / 180) / (16f / 9);
        float distance = .82f / halfAngle;
        var forward = new Vector3(0, MathF.Sin(.35f), MathF.Cos(.35f));
        var view = Matrix4x4.CreateLookAt(-distance * forward, Vector3.Zero, Vector3.UnitY)
                   * Matrix4x4.CreateFromQuaternion(rotation);
        // Rotate about the original center, not the camera.
        view.Translation = new Vector3(0, 0, -distance);
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(2 * MathF.Atan(halfAngle), aspect, .005f, 50f);
        projection.M22 = (float)zoom * Math.Min(1, aspect) / halfAngle;
        projection.M11 = projection.M22 / aspect;
        projection.M31 = (float)(-2 * panX / size.Width);
        projection.M32 = (float)(2 * panY / size.Height);
        return (view, projection);
    }

    private Bitmap Render(Size size)
    {
        var (view, projection) = Camera(size);
        if (FallbackReason == null)
        {
            try
            {
                gpu ??= new GlRenderer.Model(mesh);
                if (frame == null || frame.Size != size)
                {
                    frame?.Dispose();
                    pixels = GC.AllocateArray<int>(checked(size.Width * size.Height), pinned: true);
                    frame = new Bitmap(size.Width, size.Height, size.Width * 4, PixelFormat.Format32bppPArgb,
                        Marshal.UnsafeAddrOfPinnedArrayElement(pixels, 0));
                    dirty = true;
                }
                if (dirty) gpu.Render(pixels!, size, view, projection);
                dirty = false;
                return frame;
            }
            catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException
                or System.ComponentModel.Win32Exception or EntryPointNotFoundException or DllNotFoundException)
            {
                FallbackReason = ex.Message;
                System.Diagnostics.Trace.WriteLine("STL software fallback: " + ex.Message);
                gpu?.Dispose();
                gpu = null;
                frame?.Dispose();
                frame = null;
                pixels = null;
            }
        }
        if (software == null || software.Size != size)
        {
            software?.Dispose();
            software = new Rasterizer(size);
            dirty = true;
        }
        if (dirty) software.Render(mesh, view, projection);
        dirty = false;
        return software.Image;
    }

    public void Draw(Graphics g, Rectangle bounds)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (bounds.Width <= 0 || bounds.Height <= 0 || !g.IsVisible(bounds)) return;
        var image = Render(bounds.Size);
        GraphicsState saved = g.Save();
        try
        {
            g.SetClip(bounds, CombineMode.Intersect);
            if (image.Size == bounds.Size) g.DrawImageUnscaled(image, bounds.Location);
            else g.DrawImage(image, bounds);
        }
        finally { g.Restore(saved); }
    }

    public void Dispose()
    {
        if (disposed) return;
        gpu?.Dispose();
        frame?.Dispose();
        pixels = null;
        software?.Dispose();
        disposed = true;
    }
}
