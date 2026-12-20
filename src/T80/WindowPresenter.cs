using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Direct2D;
using Windows.Win32.Graphics.Direct2D.Common;
using Windows.Win32.Graphics.Dxgi.Common;

namespace T80;

// The UI thread owns one refresh-synchronized target per standalone HWND.
// Both surfaces use physical pixels. No scaling, smoothing or font changes.
internal sealed unsafe class WindowPresenter(nint handle) : IDisposable
{
    private ID2D1Factory* factory;
    private ID2D1HwndRenderTarget* target;
    private ID2D1Bitmap* bitmap;
    private Size size;
    private bool unavailable;
    private VgaSurface? transcript, previous;

    // Transcript tiles include GDI+ images drawn over the text. Keep their
    // composite intact between partial updates (caret, animation, selection).
    internal VgaSurface Transcript(Size next, ref Rectangle damage)
    {
        if (transcript?.Size != next)
        {
            transcript?.Dispose();
            transcript = new VgaSurface(next, 1);
            damage = new Rectangle(Point.Empty, next);
        }
        else if (!unavailable && previous != transcript) damage = new Rectangle(Point.Empty, next);
        return transcript;
    }

    private void Prepare(Size next)
    {
        D2D_SIZE_U pixels = new() { width = (uint)next.Width, height = (uint)next.Height };
        D2D1_PIXEL_FORMAT format = new()
        {
            format = DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM,
            alphaMode = D2D1_ALPHA_MODE.D2D1_ALPHA_MODE_IGNORE
        };
        if (factory == null)
        {
            PInvoke.D2D1CreateFactory(D2D1_FACTORY_TYPE.D2D1_FACTORY_TYPE_SINGLE_THREADED,
                typeof(ID2D1Factory).GUID, null, out void* created).ThrowOnFailure();
            factory = (ID2D1Factory*)created;
        }
        if (target == null)
        {
            D2D1_RENDER_TARGET_PROPERTIES properties = new() { pixelFormat = format, dpiX = 96, dpiY = 96 };
            D2D1_HWND_RENDER_TARGET_PROPERTIES window = new()
            {
                hwnd = new HWND(handle), pixelSize = pixels,
                presentOptions = D2D1_PRESENT_OPTIONS.D2D1_PRESENT_OPTIONS_NONE
            };
            ID2D1HwndRenderTarget* created;
            factory->CreateHwndRenderTarget(properties, window, &created);
            target = created;
        }
        else
        {
            bitmap->Release();
            bitmap = null;
            target->Resize(pixels);
        }
        D2D1_BITMAP_PROPERTIES source = new() { pixelFormat = format, dpiX = 96, dpiY = 96 };
        ID2D1Bitmap* image;
        target->CreateBitmap(pixels, null, 0, source, &image);
        bitmap = image;
        size = next;
    }

    internal bool Present(VgaSurface frame, Rectangle? damage = null)
    {
        if (unavailable) return false;
        try
        {
            if (size != frame.Size) Prepare(frame.Size);
            // A cursor blink should upload just the underline. Always upload the
            // complete image after switching buffers or recreating a target.
            var bounds = new Rectangle(Point.Empty, size);
            var area = previous == frame && damage.HasValue ? Rectangle.Intersect(bounds, damage.Value) : bounds;
            if (area.Width > 0 && area.Height > 0)
            {
                D2D_RECT_U region = new()
                {
                    left = (uint)area.Left, top = (uint)area.Top,
                    right = (uint)area.Right, bottom = (uint)area.Bottom
                };
                fixed (int* data = frame.Pixels)
                    bitmap->CopyFromMemory(&region, data + area.Top * size.Width + area.Left, (uint)size.Width * 4);
            }
            target->BeginDraw();
            target->DrawBitmap(bitmap, (D2D_RECT_F*)null, 1,
                D2D1_BITMAP_INTERPOLATION_MODE.D2D1_BITMAP_INTERPOLATION_MODE_NEAREST_NEIGHBOR, (D2D_RECT_F*)null);
            target->EndDraw().ThrowOnFailure();
            previous = frame;
            return true;
        }
        catch (Exception ex) when (ex is ExternalException or ArgumentException or OutOfMemoryException
            or DllNotFoundException or EntryPointNotFoundException)
        {
            // D2DERR_RECREATE_TARGET allows another attempt on the next paint.
            // Otherwise use the completed software frame for this HWND.
            unavailable = ex.HResult != unchecked((int)0x8899000C);
            ReleaseTarget();
            return false;
        }
    }

    private void ReleaseTarget()
    {
        if (bitmap != null) bitmap->Release();
        if (target != null) target->Release();
        bitmap = null;
        target = null;
        previous = null;
        size = Size.Empty;
    }

    public void Dispose()
    {
        ReleaseTarget();
        if (factory != null) factory->Release();
        factory = null;
        transcript?.Dispose();
        transcript = null;
    }
}
