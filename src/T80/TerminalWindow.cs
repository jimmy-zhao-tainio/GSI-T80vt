using System.Runtime.InteropServices;
using T80.Layout;
using T80.Lisp;
using T80.Terminal;
using T80.Vi;
using T80.Views;

namespace T80;

internal sealed partial class TerminalWindow : Form
{
    private readonly Icon windowIcon = new(typeof(TerminalWindow), "Assets.t80.ico");
    private TerminalCanvas? canvas;
    private WindowPresenter? presenter;
    private bool paintingWindow;
    private ViewPipe? pipe;
    private TerminalSession? session;
    private LispDesk? lisp;
    private ViDesk? vi;
    private Result? viResult;
    private readonly Func<ViHistoryStore>? historyProvider;
    internal ViDesk Editor => vi ?? throw new InvalidOperationException("No editor.");
    private ShellLinkListener? listener;
    private readonly bool linkOnStart;
    private ShellLink? Link => listener?.Current;
    internal bool Linked => Link?.Connected == true;
    internal LispDesk Desk => lisp ?? throw new InvalidOperationException("No editor.");
    internal TerminalCanvas Display => canvas ?? throw new InvalidOperationException("No display.");
    private bool selectingSource;
    private readonly System.Windows.Forms.Timer blink = new() { Interval = 530 };
    private readonly System.Windows.Forms.Timer statusFrames = new() { Interval = ViStatus.FrameMs };
    private readonly System.Windows.Forms.Timer animation = new() { Interval = 15 };
    private readonly System.Windows.Forms.Timer selectionScroll = new() { Interval = 45 };
    private readonly string[] args;
    private bool caret = true, finished, draggingScroll;
    private int scale = 1, scrollHandleOffset;
    private Point lastPointer, clickOrigin, hover;
    private Tile? dragging;
    private ListingEntry? pressedEntry;
    private bool rightButton;
    private readonly WheelMotion wheel = new();
    private char? highSurrogate;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    internal TerminalWindow(string[] args, Func<ViHistoryStore>? historyProvider = null)
    {
        this.historyProvider = historyProvider;
        var option = args.FirstOrDefault();
        linkOnStart = !string.Equals(option, "-NoLink", StringComparison.OrdinalIgnoreCase);
        this.args = !linkOnStart || string.Equals(option, "-Link", StringComparison.OrdinalIgnoreCase)
            ? args[1..] : args;
        BackColor = Color.Black;
        AutoScaleMode = AutoScaleMode.None;
        // Let Windows erase to BackColor while the first WM_PAINT is still queued.
        SetStyle(ControlStyles.AllPaintingInWmPaint, false);
        Icon = windowIcon;
        AllowDrop = true;
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(320, 192);
        var work = System.Windows.Forms.Screen.PrimaryScreen!.WorkingArea;
        scale = Math.Max(1, (DeviceDpi + 48) / 96);
        ClientSize = new Size(Math.Min(976 * scale, work.Width * 9 / 10),
            Math.Min(624 * scale, work.Height * 4 / 5));
        blink.Tick += (_, _) =>
        {
            if (canvas == null || lisp?.Visible == true || vi?.Visible == true ||
                canvas.Transcript.Focus != null || !canvas.Screen.CursorVisible) return;
            if (canvas.CaretBounds.IsEmpty) return;
            caret = !caret;
            Invalidate(canvas.CaretBounds);
        };
        statusFrames.Tick += (_, _) =>
        {
            var strip = StatusStripBounds();
            if (strip.IsEmpty) statusFrames.Stop();
            else Invalidate(strip);
        };
        selectionScroll.Tick += (_, _) =>
        {
            if (!PointerCaptured || lisp?.Visible == true || vi?.DragSelection(lastPointer, scroll: true) != true)
                selectionScroll.Stop();
        };
        animation.Tick += (_, _) =>
        {
            if (canvas == null || WindowState == FormWindowState.Minimized)
            {
                animation.Stop();
                return;
            }
            if (vi?.Visible == true || lisp?.Visible == true)
            {
                if (lisp?.Visible != true && vi?.PlotAnimating == true) Invalidate(canvas.Area);
                else animation.Stop();
                return;
            }
            foreach (var p in canvas.Transcript.Placements)
                if (p.Tile.Animating) Invalidate(Rectangle.Intersect(canvas.Area, p.Body));
        };
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        const int useImmersiveDarkMode = 20;
        int dark = 1;
        DwmSetWindowAttribute(Handle, useImmersiveDarkMode, ref dark, sizeof(int));
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        presenter?.Dispose();
        presenter = null;
        base.OnHandleDestroyed(e);
    }

    protected override void OnShown(EventArgs e)
    {
        // Finish the black first frame before starting the shell or loading a file.
        Refresh();
        base.OnShown(e);
        if (canvas == null) StartSession();
    }

    internal void StartSession()
    {
        if (canvas != null) throw new InvalidOperationException("Already started.");
        // The native presenter and the offscreen tab both supply a complete frame.
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.Opaque, true);
        canvas = new TerminalCanvas(ClientSize, scale);
        lisp = new LispDesk(canvas.Transcript, Redraw);
        canvas.Prompt = new LispPrompt(lisp.Image, canvas.Transcript, Redraw);
        vi = new ViDesk(lisp.Image, RefreshEditor, historyProvider) { CopyToClipboard = Clipboard.SetText };
        var ui = SynchronizationContext.Current!;
        bool editorLaunch = Program.Vi(args, out var file);
        vi.LastPaneClosed = () =>
        {
            if (editorLaunch)
            {
                // Finish dispatching the Vi command before disposing its window.
                ui.Post(_ => { if (!IsDisposed) Close(); }, null);
                return;
            }
            viResult = null;
            caret = true;
            canvas.Transcript.ReturnToCaret();
            canvas.Reflow();
        };
        vi.FocusLive = canvas.Transcript.FocusLive;
        vi.DisplayResult = result =>
        {
            if (canvas.Transcript.Suspended) result.Dispose();
            else
            {
                viResult = result;
                canvas.Transcript.InsertResult(result);
            }
            Redraw();
        };
        var screen = canvas.Screen;
        try
        {
            pipe = new ViewPipe(Open);
            var directory = Program.Demo(args) ? AppContext.BaseDirectory : Environment.CurrentDirectory;
            session = new TerminalSession(Program.Command(args, pipe.Name), directory,
                screen.Columns, screen.Rows, ui, Receive, Exit);
            screen.Reply += session.Send;
            blink.Start();
            if (editorLaunch) vi.Open(file);
            if (Program.Lisp(args) && lisp.Open(args.ElementAtOrDefault(1)) &&
                args[0].Equals("-Run", StringComparison.OrdinalIgnoreCase)) _ = lisp.Evaluate();
            if (linkOnStart) ToggleLink();
        }
        catch (Exception ex)
        {
            Receive("Unable to start session\r\n" + ex.Message);
            Exit(-1);
        }
        Invalidate();
    }

    private void Receive(string data)
    {
        if (canvas == null) return;
        canvas.Screen.Feed(data);
        pipe?.AfterOutput(canvas.Screen);
        canvas.Reflow();
        Link?.Output(data);
        Link?.FocusChanged();
        caret = true;
        Invalidate();
    }

    private async void Exit(int code)
    {
        if (finished || canvas == null) return;
        finished = true;
        blink.Stop();
        if (Link is { } connection) await connection.Finish(code);
        if (IsDisposed) return;
        EndLink();
        if (code == 0) { Close(); return; }
        Receive($"\r\n[exit {code}]");
    }

    private async Task<bool> Open(ViewRequest request)
    {
        if (request.Entries != null)
        {
            canvas?.Transcript.AttachLinks(request.Entries);
            return true;
        }
        if (canvas == null || canvas.Screen.AlternateScreen) return false;
        if (request.Mist)
        {
            if (lisp?.Visible == true || vi?.Visible == true) return false;
            var recipe=request.Stereo;
            if (request.Paths is [var sceneFile])
            {
                // Named and explicit scenes share one editable source snapshot.
                try { recipe=Acoustics.StudioRecipe.Script(LispDesk.ReadSource(sceneFile)); }
                catch (Exception ex) when (LispDesk.FileError(ex)) { return false; }
            }
            if (recipe == null) return false;
            if (recipe.NeedsLisp)
            {
                if (lisp==null || lisp.Busy) return false;
                var reply=await lisp.Image.Ask(new("mist",recipe.Lisp));
                if (reply.Error!=null || IsDisposed || canvas.Screen.AlternateScreen || lisp.Visible || vi?.Visible==true)
                    return false;
                recipe=recipe.WithInitial(reply.Value);
            }
            var view = new Acoustics.StudioView(recipe);
            canvas.Deselect();
            canvas.Transcript.InsertLive(view);
            Redraw();
            return true;
        }
        if (request.Listen != null || request.SweepFile != null)
        {
            if (lisp?.Visible == true || vi?.Visible == true) return false;
            canvas.Deselect();
            var listener = new Audio.ListenView(Invalidate, gains: Audio.ListenGains.Local());
            canvas.Transcript.InsertLive(listener);
            if (request.SweepFile is { } file) _ = listener.OpenSweepFile(file);
            else if (request.Listen is { } source) listener.Open(source);
            Redraw();
            return true;
        }
        if ((request.Room ?? request.Pulse) is { } impulse)
        {
            if (lisp == null || lisp.Busy || vi?.Visible == true) return false;
            canvas.Deselect();
            // The pipe accepts only a literal Windows path or the demo sentinel.
            string argument = impulse == "demo" ? "" : $" \"{impulse.Replace('\\', '/')}\"";
            string option = argument == "" ? "" : (request.Room != null ? " :directory" : " :file") + argument;
            if (request.Setup)
            {
                string samples = Path.Combine(AppContext.BaseDirectory, "samples").Replace('\\', '/');
                string[] modules = ["measure", "room-cal", "room-signal", "room-setup"];
                if (request.Flex) modules = [.. modules, "room-stereo-capture", "room-stereo",
                    "room-stereo-view", "room-stereo-tail", "room-flex"];
                string body = string.Concat(modules.Select(name => $"(load \"{samples}/{name}.lisp\")\n"));
                string entry = request.Flex ? "studio::flex" : "studio:setup";
                return lisp.Open(null, body + $"({entry}{argument})") && await lisp.Evaluate(fromShell: true);
            }
            string recipe = request.Room != null
                ? $"(cl-user::bass-room{option}\n    :sections 3)"
                : $"(cl-user::pulse{option}\n    :hz 42 :cycles 4 :tail-ms 200 :origin nil\n    :q 4)";
            return lisp.Open(null, recipe) && await lisp.Evaluate(fromShell: true);
        }
        if (request.Weather is { } place)
        {
            if (lisp?.Visible == true || vi?.Visible == true) return false;
            canvas.Deselect();
            var weather = new Weather.WeatherView(place, Redraw, Weather.WeatherPosition.LocalPath);
            canvas.Transcript.InsertLive(weather);
            _ = weather.Load();
            Redraw();
            return true;
        }
        if (request.Data is { } data)
        {
            if (lisp == null || vi?.Visible == true || lisp.Visible) return false;
            canvas.Deselect();
            canvas.Transcript.InsertResult(lisp.Image.Inspect(data));
            Redraw();
            return true;
        }
        if (request.Paths.Length is < 1 or > 32) return false;
        if (request.LispPrompt)
        {
            if (canvas.Prompt is not { Active: false, Busy: false } prompt ||
                lisp is not { Visible: false, Busy: false } || vi?.Visible == true) return false;
            canvas.Deselect();
            prompt.Open(request.Paths[0]);
            return true;
        }
        if (request.RunLisp)
        {
            if (lisp == null || lisp.Busy || vi?.Visible == true) return false;
            canvas.Deselect();
            if (request.ReplaySubs is { } subs)
            {
                string samples = Path.GetDirectoryName(request.Paths[0])!.Replace('\\', '/');
                string recipe = $"""
                    (in-package :cl-user)
                    (let ((*source-directory* "{samples}/") (*arguments* '(:load-only)))
                      (load (beside-source "room-replay.lisp")))
                    (room-replay:display (room-replay:experiment nil {subs}))
                    """;
                return lisp.Open(null, recipe) && await lisp.Evaluate(fromShell: true);
            }
            return lisp.Open(request.Paths[0]) && await lisp.Evaluate(fromShell: true);
        }
        if (request.Edit)
        {
            if (lisp?.Visible == true) lisp.Toggle();
            if (request.Scratch) Editor.Open(directory: request.Paths[0]);
            else Editor.Open(request.Paths[0]);
            return true;
        }
        var gallery = canvas.Transcript.Insert(request);
        canvas.Deselect();
        Redraw();
        foreach (var tile in gallery.Tiles) LoadTile(tile);
        return true;
    }

    private async void LoadTile(Tile tile)
    {
        await tile.Load();
        if (!IsDisposed) Redraw();
    }

    private void RefreshEditor()
    {
        if (vi is not { Visible: true, StatusAnimating: true }) statusFrames.Stop();
        Link?.FocusChanged();
        Invalidate();
    }

    private Rectangle StatusStripBounds()
    {
        if (!(tab?.Visible ?? Visible) || WindowState == FormWindowState.Minimized || canvas == null ||
            lisp?.Visible == true || vi is not { Visible: true, StatusAnimating: true }) return Rectangle.Empty;
        var pane = vi.Panes.Current;
        var bounds = pane.Bounds;
        if (vi.Panes.StatusAt(new(bounds.Left, bounds.Bottom)) != pane) return Rectangle.Empty;
        return new(bounds.Left, bounds.Bottom, bounds.Width, canvas.Font.CellHeight);
    }

    private void Redraw()
    {
        canvas?.Reflow();
        Link?.FocusChanged();
        Invalidate();
    }

    internal void ToggleLink()
    {
        if (listener != null) { EndLink(); return; }
        if (canvas == null || finished || session == null) return;
        listener = new ShellLinkListener(changed => new ShellLink(canvas.Screen, session,
            () => lisp?.Visible == true ? "lisp" : vi?.Visible == true ? "vi" :
                canvas.Transcript.Focus != null ? "viewer" : canvas.Prompt?.Active == true ? "lisp" : "shell",
            () => pipe?.Reading == true && canvas.Prompt?.Active != true, changed));
        _ = RunLink(listener);
    }

    private async Task RunLink(ShellLinkListener active)
    {
        await active.Run();
        if (listener == active) EndLink();
    }

    private void EndLink()
    {
        var previous = listener;
        listener = null;
        previous?.Dispose();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (canvas == null || WindowState == FormWindowState.Minimized ||
            ClientSize.Width < 1 || ClientSize.Height < 1) return;
        int oldX = canvas.Screen.Columns, oldY = canvas.Screen.Rows;
        canvas.Resize(ClientSize, scale);
        if (oldX != canvas.Screen.Columns || oldY != canvas.Screen.Rows)
        {
            session?.Resize(canvas.Screen.Columns, canvas.Screen.Rows);
            Link?.Resized();
        }
        Link?.FocusChanged();
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (canvas == null) { e.Graphics.Clear(Color.Black); return; }
        // Printing, DrawToBitmap and VS Code supply their own destinations.
        var window = paintingWindow ? presenter ??= new WindowPresenter(Handle) : null;
        Rectangle damage = e.ClipRectangle;
        if (lisp?.Visible == true || vi?.Visible == true)
        {
            bool editing = lisp?.Visible != true;
            canvas.DrawEditor(InputFocused, editing ? null : lisp!.Editor, editing ? vi : null);
            if (window?.Present(canvas.Font) != true) canvas.Font.Present(e.Graphics);
            animation.Enabled = editing && vi!.PlotAnimating;
            statusFrames.Enabled = editing && !StatusStripBounds().IsEmpty;
        }
        else if (window != null)
        {
            var frame = window.Transcript(canvas.Font.Size, ref damage);
            using (var buffer = frame.DrawingContext())
            {
                buffer.SetClip(damage);
                PaintTranscript(buffer, damage);
            }
            if (!window.Present(frame, damage)) frame.Present(e.Graphics);
        }
        else PaintTranscript(e.Graphics, damage);
        // A keyboard command can replace the map with freshly laid out
        // panes under a stationary mouse. Hit-test without moving the map.
        if (vi?.Visible == true || Cursor == Cursors.Cross) UpdatePointer(hover);
    }

    private void PaintTranscript(Graphics graphics, Rectangle damage)
    {
        if (damage == canvas!.CaretBounds && canvas.Transcript.Focus == null)
            canvas.RepaintCaret(graphics, InputFocused && caret && !finished);
        else
        {
            if (!canvas.RepaintAnimation(graphics, damage))
                canvas.Paint(graphics, InputFocused && (caret || canvas.Prompt?.Active == true) && !finished);
            animation.Enabled = canvas.Transcript.Placements.Any(p => p.Tile.Animating);
        }
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        caret = true;
        if (session != null && !finished) blink.Start();
        Invalidate();
    }

    protected override void OnDeactivate(EventArgs e)
    {
        blink.Stop();
        Invalidate();
        base.OnDeactivate(e);
    }

    private void Send(string value)
    {
        if (canvas == null || finished || session == null) return;
        canvas.Deselect();
        canvas.Transcript.Follow();
        caret = true;
        Link?.LocalInput();
        session.Send(value);
        Redraw();
    }

    private void CopySelection()
    {
        if (canvas == null || !canvas.Selected) return;
        string text = canvas.SelectedText();
        try { if (text.Length != 0) Clipboard.SetText(text); }
        catch (ExternalException) { return; }
        canvas.Deselect();
        Invalidate();
    }

    private void Paste()
    {
        if (canvas == null) return;
        if (canvas.Prompt is { Active: true } prompt) { prompt.Paste(); return; }
        try
        {
            if (Clipboard.ContainsText()) Send(KeyEncoder.Paste(Clipboard.GetText(), canvas.Screen.BracketedPaste));
        }
        catch (ExternalException) { }
    }

    private static bool ScaleKey(Keys keys) => keys.HasFlag(Keys.Control) && !keys.HasFlag(Keys.Alt) &&
        (keys & Keys.KeyCode) is Keys.Oemplus or Keys.OemMinus or Keys.Add or Keys.Subtract or Keys.D0;

    protected override bool ProcessCmdKey(ref Message msg, Keys keys)
    {
        if (canvas == null) return base.ProcessCmdKey(ref msg, keys);
        var flow = canvas.Transcript;
        var key = keys & Keys.KeyCode;
        if (tab != null && keys == (Keys.Control | Keys.S) && lisp?.Visible != true && vi?.Visible == true)
        {
            vi.SaveFromHost();
            return true;
        }
        if (keys == (Keys.Alt | Keys.F4)) return base.ProcessCmdKey(ref msg, keys);
        if (keys == (Keys.Alt | Keys.Z))
        {
            bool repeat = (msg.LParam.ToInt64() & (1L << 30)) != 0;
            if (lisp?.Visible == true)
            {
                if (!repeat) lisp.Editor.Wrap = !lisp.Editor.Wrap;
            }
            else if (vi?.Visible == true) return repeat || vi.Key(keys);
            else if (flow.Focus is { IsText: true } preview)
            {
                if (!repeat && !preview.Markdown) preview.Wrap = !preview.Wrap;
            }
            else if (flow.Focus?.Result is { Active: false } value)
            {
                if (!repeat) value.Wrap = !value.Wrap;
            }
            else return base.ProcessCmdKey(ref msg, keys);
            Invalidate();
            return true;
        }
        if (keys == (Keys.Control | Keys.Shift | Keys.F8))
        {
            // Holding the revoke chord must not re-enable the link.
            if ((msg.LParam.ToInt64() & (1L << 30)) == 0) ToggleLink();
            return true;
        }
        if (lisp != null && (lisp.Visible || vi?.Visible == true || !canvas.Screen.AlternateScreen))
        {
            if (!lisp.Visible && keys == Keys.F6 && flow.Focus?.Live is { } instrument &&
                (!Editor.Visible || Editor.EditingLive(instrument)))
            {
                if ((msg.LParam.ToInt64() & (1L << 30)) == 0)
                {
                    if (Editor.Visible) Editor.Toggle();
                    else Editor.Open(directory: pipe?.PromptDirectory, live: instrument);
                }
                return true;
            }
            bool viSource = viResult != null && flow.Focus?.Result == viResult;
            if (!lisp.Visible && (keys == (Keys.Control | Keys.Shift | Keys.E) ||
                (keys == Keys.F6 && viSource && vi is not { Visible: true, CellAtCaret: true })))
            {
                if ((msg.LParam.ToInt64() & (1L << 30)) == 0)
                {
                    flow.Focus?.Listen?.BeforeEdit();
                    Editor.Toggle();
                    if (!Editor.Visible && viSource) _ = lisp.Event(viResult!, "");
                }
                return true;
            }
            if (keys == (Keys.Control | Keys.Shift | Keys.L) ||
                (keys == Keys.F6 && (lisp.Visible || (vi?.Visible != true && flow.Focus?.Result != null))))
            {
                flow.Focus?.Listen?.BeforeEdit();
                lisp.Toggle();
                return true;
            }
            if (lisp.Visible || vi?.Visible == true || flow.Focus?.Result != null || lisp.Busy || canvas.Prompt?.Active == true)
            {
                if (keys == (Keys.Control | Keys.G)) { _ = lisp.Interrupt(); return true; }
                if (keys == (Keys.Control | Keys.Shift | Keys.G)) { lisp.Reset(); return true; }
            }
            if (lisp.Visible)
            {
                if (key == Keys.Escape) caret = true;
                return lisp.Key(keys) || base.ProcessCmdKey(ref msg, keys);
            }
            if (vi?.Visible == true) return vi.Key(keys) || base.ProcessCmdKey(ref msg, keys);
            if (flow.Focus == null && canvas.Prompt is { } prompt)
            {
                if (!prompt.Active && keys == (Keys.Alt | Keys.V) && pipe?.PromptDirectory is string folder)
                {
                    if ((msg.LParam.ToInt64() & (1L << 30)) == 0)
                    {
                        prompt.Paste(folder);
                        if (prompt.Active) canvas.Deselect();
                    }
                    return true;
                }
                bool copyShell = canvas.Selected && keys is (Keys.Control | Keys.C) or (Keys.Control | Keys.Shift | Keys.C);
                bool scrollShell = keys is (Keys.Shift | Keys.PageUp) or (Keys.Shift | Keys.PageDown);
                if (prompt.Active && !copyShell && !scrollShell && !ScaleKey(keys))
                {
                    if (keys == (Keys.Alt | Keys.V) && (msg.LParam.ToInt64() & (1L << 30)) != 0) return true;
                    if (keys == Keys.Escape) caret = true;
                    canvas.Deselect();
                    return prompt.Key(keys) || base.ProcessCmdKey(ref msg, keys);
                }
            }
        }
        if (flow.Focus?.Listen is { EnteringBand: true } band)
        {
            if (key is not (Keys.Back or Keys.Delete or Keys.Escape or Keys.Enter)) return base.ProcessCmdKey(ref msg, keys);
            band.Key(key);
            Invalidate();
            return true;
        }
        if (flow.Focus?.Result is { Inspector: { } inspector } inspected)
        {
            if (inspector.Filtering)
            {
                if (key is not (Keys.Back or Keys.Escape or Keys.Enter)) return base.ProcessCmdKey(ref msg, keys);
                inspector.Key(key.ToString().ToUpperInvariant());
                Redraw();
                return true;
            }
            if (key is Keys.L or Keys.M)
            {
                if ((msg.LParam.ToInt64() & (1L << 30)) == 0 &&
                    Editor.OpenRecipe(inspector, key == Keys.M, pipe?.PromptDirectory))
                    viResult = inspected;
                Redraw();
                return true;
            }
            if (key == Keys.Enter)
            {
                inspector.Key("ENTER");
                Redraw();
                return true;
            }
        }
        if (flow.Focus?.Result is { RoomSetup: true } setup)
        {
            if (key is Keys.Escape or Keys.Q)
            {
                if (lisp!.Busy) _ = lisp.Interrupt();
                _ = lisp!.Event(setup, "DISARM");
            }
            if (key is Keys.Space or Keys.P or Keys.T && (msg.LParam.ToInt64() & (1L << 30)) != 0) return true;
        }
        if (flow.TryLeaveViewer(key)) { caret = true; Redraw(); return true; }
        if (finished && key == Keys.Enter) { Close(); return true; }
        if (flow.Focus is { } tile)
        {
            if (tile.Live is { } live && key is not (Keys.Enter or Keys.Tab))
            {
                if (live is Audio.ListenView && key is Keys.Space or Keys.P or Keys.A or Keys.H or Keys.I
                    or Keys.M or Keys.O or Keys.S or Keys.T or Keys.Back or Keys.V or Keys.B or Keys.L or Keys.R or Keys.C)
                {
                    if ((keys & (Keys.Control | Keys.Alt)) != 0 || (msg.LParam.ToInt64() & (1L << 30)) != 0)
                        return true;
                }
                if (live is Acoustics.StudioView && key is Keys.Space or Keys.R or Keys.F or Keys.I or Keys.M or Keys.P or Keys.E &&
                    (msg.LParam.ToInt64() & (1L << 30)) != 0) return true;
                live.Key(key);
                Invalidate();
                return true;
            }
            if (tile.Result is { } result && key is not (Keys.Enter or Keys.Tab))
            {
                if (keys == (Keys.Control | Keys.C))
                {
                    try { if (result.Value.Length != 0) Clipboard.SetText(result.Value); }
                    catch (ExternalException) { }
                }
                else _ = lisp!.Event(result, key switch
                {
                    Keys.PageDown => "PAGEDOWN", Keys.PageUp => "PAGEUP", Keys.F5 => "",
                    _ => key.ToString().ToUpperInvariant()
                });
                return true;
            }
            switch (key)
            {
                case Keys.Enter: flow.Select(tile, !flow.Inspecting); break;
                case Keys.R: tile.Reset(); break;
                case Keys.M when tile.CanRenderMarkdown:
                    if ((msg.LParam.ToInt64() & (1L << 30)) == 0) tile.Markdown = !tile.Markdown;
                    break;
                case Keys.Left or Keys.Right when tile.IsText:
                    tile.ScrollText(flow.Placements.First(p => p.Tile == tile).Body,
                        key == Keys.Left ? -8 : 8, 0, canvas.Font.CellHeight);
                    break;
                case Keys.Tab when flow.Inspecting: flow.Cycle(keys.HasFlag(Keys.Shift) ? -1 : 1); break;
                case Keys.Up: case Keys.Down: case Keys.PageUp: case Keys.PageDown:
                    var area = flow.Placements.First(p => p.Tile == tile).Body;
                    int steps = key is Keys.Up or Keys.Down ? 1 : 5;
                    if (key is Keys.Down or Keys.PageDown) steps *= -1;
                    tile.Wheel(area, new(area.X + area.Width / 2, area.Y + area.Height / 2),
                        steps, canvas.Font.CellHeight);
                    break;
            }
            Redraw();
            return true;
        }
        if (keys == (Keys.Control | Keys.Shift | Keys.C) ||
            keys == (Keys.Control | Keys.C) && canvas.Selected)
        {
            CopySelection();
            return true;
        }
        if (keys == (Keys.Control | Keys.Shift | Keys.V) || keys == (Keys.Control | Keys.V)
            || keys == (Keys.Shift | Keys.Insert))
        {
            Paste();
            return true;
        }
        // Keep the former shortcut from submitting the command line as Ctrl+M.
        if (keys == (Keys.Control | Keys.Shift | Keys.M)) return true;
        if (ScaleKey(keys))
        {
            scale = key == Keys.D0 ? Math.Max(1, (DeviceDpi + 48) / 96) :
                Math.Clamp(scale + (key is Keys.Oemplus or Keys.Add ? 1 : -1), 1, 4);
            OnResize(EventArgs.Empty);
            return true;
        }
        if (keys == (Keys.Shift | Keys.PageUp) || keys == (Keys.Shift | Keys.PageDown))
        {
            flow.Scroll((key == Keys.PageUp ? -1 : 1) * (canvas.Area.Height - canvas.Font.CellHeight));
            Redraw();
            return true;
        }
        if (KeyEncoder.Encode(keys, canvas.Screen.ApplicationCursorKeys) is { } sequence)
        {
            if (key == Keys.Escape) flow.ReturnToCaret();
            Send(sequence);
            return true;
        }
        return base.ProcessCmdKey(ref msg, keys);
    }

    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        e.Handled = true;
        if (lisp?.Visible == true) { lisp.Type(e.KeyChar); return; }
        if (vi?.Visible == true) { vi.Type(e.KeyChar); return; }
        if (canvas?.Transcript.Focus?.Listen is { EnteringBand: true } band)
        {
            band.TypeBand(e.KeyChar);
            Invalidate();
            return;
        }
        if (canvas?.Transcript.Focus?.Result?.Inspector is { Filtering: true } filter)
        {
            filter.Type(e.KeyChar);
            Redraw();
            return;
        }
        if (canvas == null || canvas.Transcript.Focus != null || char.IsControl(e.KeyChar)) return;
        if (char.IsHighSurrogate(e.KeyChar)) { highSurrogate = e.KeyChar; return; }
        string text = char.IsLowSurrogate(e.KeyChar) && highSurrogate is char first
            ? new string([first, e.KeyChar]) : e.KeyChar.ToString();
        highSurrogate = null;
        if (canvas.Prompt is { Active: true } prompt && !canvas.Transcript.Suspended)
        {
            canvas.Deselect();
            prompt.Insert(text);
            return;
        }
        if (InputModifiers == Keys.Alt) text = "\x1b" + text;
        Send(text);
    }

    protected override void WndProc(ref Message m)
    {
        const int WM_PAINT = 0x000F;
        if (m.Msg == WM_PAINT && tab == null && canvas != null && WindowState != FormWindowState.Minimized)
        {
            paintingWindow = true;
            try { base.WndProc(ref m); }
            finally { paintingWindow = false; }
            return;
        }
        const int WM_MOUSEWHEEL = 0x020A, WM_MOUSEHWHEEL = 0x020E, MK_SHIFT = 4, MK_CONTROL = 8;
        if (m.Msg is WM_MOUSEWHEEL or WM_MOUSEHWHEEL && canvas != null)
        {
            bool sideways = m.Msg == WM_MOUSEHWHEEL;
            int raw = unchecked((short)(m.WParam.ToInt64() >> 16));
            var point = PointToClient(new Point(unchecked((int)m.LParam.ToInt64())));
            // Positive horizontal packets go right, positive vertical ones go up.
            if (!sideways && (m.WParam.ToInt64() & MK_CONTROL) != 0 && lisp?.Visible != true &&
                vi is { Visible: true, Matrix: { } matrix })
            {
                matrix.Gain(raw / 40d);
                Invalidate();
            }
            else if (raw != 0)
            {
                Keys modifiers = Keys.None;
                if ((m.WParam.ToInt64() & MK_SHIFT) != 0) modifiers |= Keys.Shift;
                if ((m.WParam.ToInt64() & MK_CONTROL) != 0) modifiers |= Keys.Control;
                ScrollAt(point, sideways, sideways ? raw : -raw, modifiers);
            }
            m.Result = 0;
            return;
        }
        base.WndProc(ref m);
    }

    private void ScrollAt(Point point, bool sideways, int delta, Keys modifiers)
    {
        if (canvas == null) return;
        // Text uses Shift to scroll sideways. Keep the actual axis and
        // packet modifiers separate for instruments with their own gestures.
        bool horizontal = sideways || (modifiers & Keys.Shift) != 0;
        if (lisp?.Visible == true)
        {
            int amount = wheel.Take(lisp.Editor, horizontal, delta, 3);
            if (amount == 0) return;
            if (horizontal) lisp.Editor.ScrollHorizontal(amount);
            else lisp.Editor.Scroll(amount);
            Invalidate();
            return;
        }
        if (vi?.Visible == true)
        {
            if (vi.Correlating) { vi.MatrixScroll(point, horizontal, delta); return; }
            if (vi.Exploring) { vi.ScrollExplorer(horizontal ? 0 : wheel.Take(vi, false, delta, 3)); return; }
            if (!horizontal && vi.CellWheel(point, delta, () => wheel.Take(vi, false, delta, 1))) return;
            bool selecting = PointerCaptured && vi.Selecting;
            var pane = selecting ? vi.Panes.Current : vi.Panes.Hit(point);
            if (pane == null) return;
            int amount = wheel.Take(pane, horizontal, delta, 3);
            if (amount == 0) return;
            int oldRow = pane.ReadingRow;
            if (horizontal) pane.ScrollHorizontal(amount);
            else pane.Scroll(amount);
            if (selecting) ExtendSelection(point);
            if (pane.Markdown && !selecting && oldRow == pane.ReadingRow) return;
            if (pane.Markdown) Invalidate();
            else Invalidate(pane.Bounds);
            return;
        }
        var flow = canvas.Transcript;
        if (flow.Focus is { } tile)
        {
            if (flow.Hit(point) is not { } placement || placement.Tile != tile) return;
            // Vertical scroll runs positive down. Positive zoom steps magnify.
            double zoomSteps = -delta / 120d;
            if (!horizontal && tile.Result?.NetworkWheel(point, zoomSteps) == true)
            {
                Invalidate(Rectangle.Intersect(canvas.Area, placement.Body));
                return;
            }
            if (tile.Live is Acoustics.StudioView mist)
            {
                if (!horizontal) mist.Wheel(point, zoomSteps);
            }
            else if (tile.Listen is { } listener)
                listener.Wheel(point, zoomSteps, sideways, modifiers);
            else if (tile.Weather is { } weather)
            {
                if (!horizontal) weather.Wheel(point, zoomSteps);
            }
            else if (tile.IsImage || tile.IsModel)
            {
                if (horizontal) return;
                tile.Wheel(placement.Body, point, zoomSteps, canvas.Font.CellHeight);
            }
            else
            {
                bool text = tile.IsText || tile.Result is { Active: false };
                int amount = wheel.Take(tile, horizontal, delta, text ? 3 : 1);
                if (amount == 0) return;
                int dx = horizontal ? amount : 0, dy = horizontal ? 0 : amount;
                if (tile.IsText) tile.ScrollText(placement.Body, dx, dy, canvas.Font.CellHeight);
                else if (tile.Result is { Active: false } value) value.Scroll(dx, dy);
                else if (tile.Result is { } result && !horizontal)
                {
                    for (int n = 0; n < Math.Abs(dy); n++)
                        _ = lisp!.Event(result, dy < 0 ? "WHEEL-UP" : "WHEEL-DOWN", point);
                    return;
                }
            }
            Invalidate(Rectangle.Intersect(canvas.Area, placement.Body));
            return;
        }
        if (horizontal) return;
        if (canvas.Prompt is { Active: true, Scrollable: true } prompt && prompt.Bounds.Contains(point))
        {
            int amount = wheel.Take(prompt, false, delta, 3);
            if (amount == 0) return;
            prompt.Input.Scroll(amount);
            Invalidate(prompt.Bounds);
            return;
        }
        if (canvas.Screen.AlternateScreen)
        {
            int count = wheel.Take(canvas.Screen, false, delta, 1);
            if (count == 0) return;
            var arrow = count < 0 ? Keys.Up : Keys.Down;
            var key = KeyEncoder.Encode(arrow, canvas.Screen.ApplicationCursorKeys)!;
            Send(string.Concat(Enumerable.Repeat(key, Math.Abs(count))));
            return;
        }
        int pixels = wheel.Take(flow, false, delta, canvas.Font.CellHeight * 3);
        if (pixels == 0) return;
        flow.Scroll(pixels);
        Redraw();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (canvas == null) return;
        hover = e.Location;
        pressedEntry = null;
        if (lisp?.Visible == true)
        {
            if (e.Button == MouseButtons.Left)
            {
                lisp.Editor.Pick(e.Location, InputModifiers.HasFlag(Keys.Shift), e.Clicks >= 2);
                PointerCaptured = selectingSource = true;
                Invalidate();
            }
            return;
        }
        if (vi?.Visible == true)
        {
            if (e.Button == MouseButtons.Left || e.Button == MouseButtons.Right &&
                vi.Panes.Hit(e.Location)?.CellHit(e.Location) != null && !vi.Correlating && !vi.Exploring)
            {
                lastPointer = e.Location;
                vi.Pick(e.Location, e.Clicks >= 2, InputModifiers.HasFlag(Keys.Shift), e.Button == MouseButtons.Right);
                if (vi.Correlating || vi.Selecting || vi.DraggingCell) PointerCaptured = true;
            }
            return;
        }
        var flow = canvas.Transcript;
        if (canvas.Prompt is { Active: true } prompt && prompt.Bounds.Contains(e.Location) &&
            !flow.Inspecting && e.Button == MouseButtons.Left)
        {
            canvas.Deselect();
            flow.Escape();
            prompt.Input.Pick(e.Location, InputModifiers.HasFlag(Keys.Shift), e.Clicks >= 2);
            PointerCaptured = selectingSource = true;
        }
        else if (flow.Hit(e.Location) is { } placement)
        {
            canvas.Deselect();
            bool network = placement.Tile.Result?.NetworkPress(e.Location, e.Button == MouseButtons.Right, e.Clicks >= 2) == true;
            bool weather = placement.Tile.Weather?.Press(e.Location, e.Button == MouseButtons.Right, e.Clicks >= 2) == true;
            var listener = placement.Tile.Listen;
            var mist = placement.Tile.Live as Acoustics.StudioView;
            flow.Press(placement.Tile, e.Button, network || weather || listener != null || mist != null ? 1 : e.Clicks);
            mist?.Press(e.Location, e.Clicks >= 2, e.Button == MouseButtons.Right);
            listener?.Press(e.Location, e.Button == MouseButtons.Right, e.Clicks >= 2);
            if (placement.Tile.Result?.Inspector is { } inspector && e.Button == MouseButtons.Left)
                inspector.Key(e.Clicks > 1 ? "DOUBLE" : "CLICK", e.Location);
            else if (!network && placement.Tile.Result is { } r && e.Button == MouseButtons.Left && e.Clicks == 1)
                _ = lisp!.Event(r, "CLICK", e.Location);
            dragging = placement.Tile;
            clickOrigin = lastPointer = e.Location;
            rightButton = e.Button == MouseButtons.Right;
            PointerCaptured = true;
        }
        else if (!flow.Inspecting)
        {
            flow.Escape();
            if (!flow.ScrollThumb.IsEmpty && e.X >= canvas.Area.Right)
            {
                draggingScroll = true;
                PointerCaptured = true;
                var thumb = flow.ScrollThumb;
                scrollHandleOffset = thumb.Contains(e.Location) ? e.Y - thumb.Y : thumb.Height / 2;
                DragScrollbar(e.Y);
            }
            else if (e.Button == MouseButtons.Right)
            {
                if (canvas.Selected) CopySelection(); else Paste();
            }
            else if (e.Button == MouseButtons.Left)
            {
                if (InputModifiers == Keys.None && flow.Focus == null && canvas.Prompt?.Active != true && pipe?.Reading == true)
                    pressedEntry = flow.LinkAt(e.Location);
                canvas.SelectionStart = canvas.SelectionEnd = flow.CellAt(e.Location);
                PointerCaptured = canvas.SelectionStart.HasValue;
            }
        }
        Redraw();
    }

    private void DragScrollbar(int y)
    {
        var flow = canvas!.Transcript;
        int track = Math.Max(1, canvas.Area.Height - flow.ScrollThumb.Height);
        flow.Seek((y - canvas.Area.Y - scrollHandleOffset) / (double)track);
    }

    private void ExtendSelection(Point point)
    {
        lastPointer = point;
        selectionScroll.Enabled = Editor.DragSelection(point);
    }

    private void UpdatePointer(Point point)
    {
        Cursor next;
        if (lisp?.Visible == true) next = Cursors.IBeam;
        else if (vi?.Visible == true)
        {
            if (vi.Correlating) next = Cursors.Cross;
            else if (vi.Exploring) next = Cursors.Default;
            else if (PointerCaptured && vi.Selecting) next = Cursors.IBeam;
            else
            {
                var pane = vi.Panes.Hit(point);
                next = pane?.LinkAt(point) != null ? Cursors.Hand :
                    pane == null || pane.Markdown ? Cursors.Default : Cursors.IBeam;
            }
        }
        else if (canvas != null)
        {
            bool linked = canvas.Prompt?.Active != true && pipe?.Reading == true && canvas.Transcript.LinkAt(point) != null;
            next = canvas.Transcript.Hit(point) != null || linked ? Cursors.Hand : Cursors.IBeam;
        }
        else return;
        if (Cursor != next)
        {
            Cursor = next;
            tab?.RequestFrame();
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (canvas == null) return;
        hover = e.Location;
        UpdatePointer(e.Location);
        if (lisp?.Visible == true)
        {
            if (selectingSource && PointerCaptured) { lisp.Editor.Pick(e.Location, true); Invalidate(); }
            return;
        }
        if (vi?.Visible == true)
        {
            if (vi.Correlating) vi.MatrixMove(e.Location);
            else if (PointerCaptured && vi.DraggingCell) vi.DragCell(e.Location);
            else if (PointerCaptured && vi.Selecting) ExtendSelection(e.Location);
            return;
        }
        if (selectingSource && PointerCaptured && canvas.Prompt is { Active: true } prompt)
        {
            prompt.Input.Pick(e.Location, true);
            Invalidate();
            return;
        }
        if (canvas.Transcript.Focus?.Weather?.Probe(e.Location) == true ||
            canvas.Transcript.Focus?.Listen?.Probe(e.Location) == true) Invalidate();
        if (pressedEntry != null && canvas.Transcript.CellAt(e.Location) != canvas.SelectionStart)
            pressedEntry = null;
        if (draggingScroll) { DragScrollbar(e.Y); Redraw(); }
        else if (dragging != null && PointerCaptured)
        {
            var placement = canvas.Transcript.Placements.FirstOrDefault(p => p.Tile == dragging);
            if (placement.Body.IsEmpty) return;
            if (dragging.Live is Acoustics.StudioView mist) mist.Drag(e.Location, lastPointer, rightButton);
            dragging.Listen?.Drag(e.Location, lastPointer, rightButton);
            dragging.Weather?.Drag(e.Location, lastPointer, rightButton);
            dragging.Result?.NetworkDrag(e.Location);
            dragging.Drag(placement.Body.Size, e.X - lastPointer.X, e.Y - lastPointer.Y, rightButton);
            lastPointer = e.Location;
            if (dragging.IsImage) Invalidate(Rectangle.Intersect(canvas.Area, placement.Body));
            else Invalidate();
        }
        else if (PointerCaptured && e.Button == MouseButtons.Left && canvas.SelectionStart.HasValue &&
            canvas.Transcript.CellAt(e.Location) is { } cell)
        {
            canvas.SelectionEnd = cell;
            Invalidate();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        hover = e.Location;
        if (e.Button == MouseButtons.Left && PointerCaptured && vi?.Selecting == true && lastPointer != e.Location)
            vi.DragSelection(e.Location);
        selectionScroll.Stop();
        vi?.ReleaseSelection();
        vi?.ReleaseCell();
        vi?.MatrixRelease();
        selectingSource = false;
        if (pressedEntry != null && e.Button == MouseButtons.Left && canvas != null &&
            !canvas.Selected && canvas.Prompt?.Active != true && pipe?.Reading == true && canvas.Transcript.LinkAt(e.Location) == pressedEntry)
        {
            canvas.Deselect();
            if (pipe.Navigate(pressedEntry))
                Send(KeyEncoder.Encode(Keys.Control | Keys.Shift | Keys.F12, false)!);
        }
        pressedEntry = null;
        dragging?.Result?.NetworkDrag(e.Location);
        dragging?.Listen?.Release(e.Location, rightButton);
        dragging?.Result?.NetworkRelease();
        if (dragging?.Weather is { } weather && e.Button is MouseButtons.Left or MouseButtons.Right)
            _ = weather.Release(e.Location, rightButton);
        if (dragging != null && rightButton && e.Location == clickOrigin) dragging.RightClick();
        dragging = null;
        draggingScroll = false;
        PointerCaptured = false;
        Invalidate();
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        if (!PointerCaptured)
        {
            selectionScroll.Stop();
            vi?.ReleaseSelection();
            vi?.ReleaseCell();
            vi?.MatrixRelease();
            selectingSource = false;
            pressedEntry = null;
            draggingScroll = false;
            dragging?.Result?.NetworkRelease();
            dragging?.Listen?.CancelGesture();
            dragging = null;
        }
        base.OnMouseCaptureChanged(e);
    }

    protected override void OnDragEnter(DragEventArgs e)
    {
        if (canvas?.Screen.AlternateScreen == false &&
            e.Data?.GetDataPresent(DataFormats.FileDrop) == true) e.Effect = DragDropEffects.Copy;
    }

    protected override void OnDragDrop(DragEventArgs e)
    {
        if (e.Data?.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            _ = Open(new ViewRequest(files, false));
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing && vi?.Dirty == true)
        {
            e.Cancel = true;
            if (lisp?.Visible == true) lisp.Toggle();
            vi.WarnUnsaved();
        }
        else if (e.CloseReason == CloseReason.UserClosing && tab != null && lisp?.Dirty == true)
        {
            e.Cancel = true;
            if (!lisp.Visible) lisp.Toggle();
            lisp.Editor.Message = "Unsaved changes";
            Invalidate();
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            blink.Dispose();
            statusFrames.Dispose();
            windowIcon.Dispose();
            animation.Dispose();
            selectionScroll.Dispose();
            EndLink();
            pipe?.Dispose();
            session?.Dispose();
            vi?.Dispose();
            lisp?.Dispose();
            canvas?.Dispose();
            canvas = null;
        }
        base.Dispose(disposing);
    }
}
