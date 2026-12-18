using System.ComponentModel;
using System.Runtime.InteropServices;
using Silk.NET.OpenGL;

namespace T80.Stl;

// A private, never-shown DC gives the renderer a WGL context without changing
// the pixel format or drawing surface of the WinForms terminal.
internal sealed class WglContext : IDisposable
{
    private nint window, dc, context, module;
    internal GL Api { get; }

    internal WglContext()
    {
        try
        {
            window = CreateWindowExW(0, "STATIC", "", unchecked((int)0x80000000), 0, 0, 1, 1,
                0, 0, 0, 0);
            if (window == 0) throw new Win32Exception();
            dc = GetDC(window);
            if (dc == 0) throw new Win32Exception();
            // PIXELFORMATDESCRIPTOR: draw to window, support OpenGL, RGBA.
            var pfd = new PixelFormatDescriptor { Size = 40, Version = 1, Flags = 0x24, ColorBits = 32 };
            int format = ChoosePixelFormat(dc, ref pfd);
            if (format == 0 || !SetPixelFormat(dc, format, ref pfd)) throw new Win32Exception();
            context = wglCreateContext(dc);
            if (context == 0) throw new Win32Exception();
            using var scope = Bind();
            module = NativeLibrary.Load("opengl32.dll", typeof(WglContext).Assembly, DllImportSearchPath.System32);
            Api = GL.GetApi(Resolve);
            var version = Api.GetStringS(StringName.Version);
            if (!Version.TryParse(version.Split(' ')[0], out var supported) || supported < new Version(3, 3))
                throw new NotSupportedException($"OpenGL 3.3 required, found {version}");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private nint Resolve(string name)
    {
        var address = wglGetProcAddress(name);
        if (address != 0 && address != 1 && address != -1 && address != 2 && address != 3) return address;
        return NativeLibrary.TryGetExport(module, name, out var symbol) ? symbol : 0;
    }

    internal Binding Bind() => new(dc, context);
    internal readonly struct Binding : IDisposable
    {
        private readonly nint oldDc, oldContext;
        internal Binding(nint dc, nint context)
        {
            oldDc = wglGetCurrentDC();
            oldContext = wglGetCurrentContext();
            if (!wglMakeCurrent(dc, context)) throw new Win32Exception();
        }
        public void Dispose() => wglMakeCurrent(oldDc, oldContext);
    }

    public void Dispose()
    {
        Api?.Dispose();
        if (context != 0) wglDeleteContext(context);
        if (dc != 0) ReleaseDC(window, dc);
        if (window != 0) DestroyWindow(window);
        if (module != 0) NativeLibrary.Free(module);
        window = dc = context = module = 0;
    }

    [StructLayout(LayoutKind.Sequential, Size = 40)]
    private struct PixelFormatDescriptor
    {
        public ushort Size, Version;
        public uint Flags;
        public byte PixelType, ColorBits;
    }

    [DllImport("user32", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint CreateWindowExW(uint ex, string cls, string name, int style,
        int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32")] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32")] private static extern nint GetDC(nint hwnd);
    [DllImport("user32")] private static extern int ReleaseDC(nint hwnd, nint dc);
    [DllImport("gdi32", SetLastError = true)] private static extern int ChoosePixelFormat(nint dc, ref PixelFormatDescriptor pfd);
    [DllImport("gdi32", SetLastError = true)] private static extern bool SetPixelFormat(nint dc, int index, ref PixelFormatDescriptor pfd);
    [DllImport("opengl32", SetLastError = true)] private static extern nint wglCreateContext(nint dc);
    [DllImport("opengl32")] private static extern bool wglDeleteContext(nint context);
    [DllImport("opengl32", SetLastError = true)] private static extern bool wglMakeCurrent(nint dc, nint context);
    [DllImport("opengl32")] private static extern nint wglGetCurrentDC();
    [DllImport("opengl32")] private static extern nint wglGetCurrentContext();
    [DllImport("opengl32", ExactSpelling = true)] private static extern nint wglGetProcAddress(string symbol);
}
