using T80.Lisp;

namespace T80;

// A native transcript view with editable Lisp source. The program and its
// data belong to this particular occurrence in scrollback.
internal abstract class LiveView(string operation, string source) : IDisposable
{
    internal string Operation => operation;
    internal string Source { get; private protected set; } = source;
    internal abstract bool IsDisposed { get; }
    internal abstract bool Animating { get; }
    internal abstract void Draw(VgaSurface font, Rectangle area);
    internal abstract void Key(Keys key);
    internal abstract void SetFocus(bool active);
    internal virtual void BeforeEdit() { }
    internal virtual ListenInput? AudioInput() => null;
    internal abstract void ApplySource(string source, string value);
    public abstract void Dispose();
}
