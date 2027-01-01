using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

/// A see-through window that always stays on top.
class Layer : NativeWindow, IDisposable
{
    static readonly Guid SessionDisplayStatus = new Guid("2B84C20E-AD23-4DDF-93DB-05FFBD7EFCA5");
    readonly bool clickable;
    IntPtr notification;
    bool recreate;
    volatile bool asleep, displayOff;
    public bool Suspended => asleep || displayOff;
    int? failedAt;
    public bool Visible { get; private set; }

    public Layer(bool clickable) { this.clickable = clickable; Open(); }
    void Open()
    {
        CreateHandle(new CreateParams { Caption = "Cat Cursor layer", Style = unchecked((int)0x80000000),
            ExStyle = 0x80000 | 0x8 | 0x80 | 0x08000000 | (clickable ? 0 : 0x20) });
        Native.SetWindowDisplayAffinity(Handle, 0x11); // WDA_EXCLUDEFROMCAPTURE
        var setting = SessionDisplayStatus;
        notification = Native.RegisterPowerSettingNotification(Handle, ref setting, 0);
    }

    void Close()
    {
        if (notification != IntPtr.Zero) Native.UnregisterPowerSettingNotification(notification);
        notification = IntPtr.Zero;
        DestroyHandle();
    }

    protected override void WndProc(ref Message m)
    {
        const int WM_ERASEBKGND = 0x14, WM_DISPLAYCHANGE = 0x7e, WM_DWMCOMPOSITIONCHANGED = 0x31e, WM_POWERBROADCAST = 0x218;
        if (m.Msg == WM_ERASEBKGND) { m.Result = (IntPtr)1; return; } // Only per-pixel alpha supplies the background.
        bool reset = m.Msg == WM_DISPLAYCHANGE || m.Msg == WM_DWMCOMPOSITIONCHANGED;
        if (m.Msg == WM_POWERBROADCAST)
        {
            int code = (int)m.WParam;
            if (code == 4) { asleep = true; reset = true; } // PBT_APMSUSPEND
            if (code == 6 || code == 7 || code == 18) { asleep = false; reset = true; } // resume
            if (code == 0x8013 && m.LParam != IntPtr.Zero) // PBT_POWERSETTINGCHANGE
            {
                var power = Marshal.PtrToStructure<Native.DISPLAYPOWER>(m.LParam);
                // A new subscription can report the current state immediately.
                // Rebuild only on a transition. A dimmed screen is still on.
                if (power.setting == SessionDisplayStatus && power.length == 4 && power.state <= 2)
                {
                    bool off = power.state == 0;
                    reset = off != displayOff;
                    displayOff = off;
                }
            }
        }
        if (reset) { Hide(); recreate = true; failedAt = null; }
        base.WndProc(ref m);
    }
    public static Size CatSize(double scale) =>
        new Size((int)Math.Ceiling(Rig.CanvasW * scale) + 1, (int)Math.Ceiling(Rig.CanvasH * scale) + 1);

    // The transparent margins of the cat and yarn are never opaque black.
    // Normal frames exit on the first pixel. Check only the live part of a reused bitmap.
    internal static unsafe bool SolidBlack(Surface canvas)
    {
        canvas.CheckAlive();
        var view = canvas.View;
        for (int y = 0; y < view.Height; y++)
        {
            uint* row = (uint*)canvas.bits + y * canvas.w;
            for (int x = 0; x < view.Width; x++) if (row[x] != 0xff000000) return false;
        }
        return true;
    }

    public bool Present(Surface s, int x, int y, double alpha)
    {
        var b = new Native.BLEND { alpha = (byte)Math.Round(255 * Math.Max(0, Math.Min(1, alpha))), format = 1 };
        if (b.alpha == 0) { Hide(); return !Suspended; }
        if (Suspended || (failedAt is int last && unchecked((uint)(Environment.TickCount - last)) < 250)) return false;
        if (s == null || SolidBlack(s)) { Hide(); return false; }
        if (recreate)
        {
            recreate = false;
            Close();
            Open();
        }
        var at = new Native.POINT { x = x, y = y }; var zero = new Native.POINT();
        var size = new Native.SIZE { w = s.View.Width, h = s.View.Height };
        if (!Native.UpdateLayeredWindow(Handle, IntPtr.Zero, ref at, ref size, s.dc, ref zero, 0, ref b, 2))
        {
            Hide(); recreate = true; failedAt = Environment.TickCount;
            return false;
        }
        failedAt = null;
        // Only a successful upload can make the window visible.
        if (!Visible && !recreate && !Suspended)
            Visible = Native.SetWindowPos(Handle, (IntPtr)(-1), 0, 0, 0, 0, 0x453); // SWP_SHOWWINDOW | SWP_NOACTIVATE
        return Visible;
    }
    public void Hide() { if (Visible) { Visible = false; Native.ShowWindow(Handle, 0); } }
    public void Raise() { if (Visible) Native.SetWindowPos(Handle, (IntPtr)(-1), 0, 0, 0, 0, 0x413); }
    public void Dispose() => Close();
}

/// Keep both HWNDs responsive even if GPU readback or DwmFlush stops returning.
/// Only the drawing thread writes the canvas. A synchronous handoff lets the
/// window thread read it without copying pixels or queueing stale frames.
sealed class OverlayWindows : IDisposable
{
    public struct Frame
    {
        public int started, left, top;
        public double alpha, dt, pointerScale;
        public bool dot, raise, away, held, toggleYarn;
        public Native.POINT pointer;
    }

    readonly Thread owner;
    readonly AutoResetEvent request = new AutoResetEvent(false);
    readonly AutoResetEvent complete = new AutoResetEvent(false);
    readonly Yarn yarn = new Yarn();
    volatile bool closing;
    Exception failure;
    Surface canvas;
    Layer cat;
    public bool HasYarn { get; private set; }
    public bool Moving { get; private set; }
    public bool Suspended => cat.Suspended;
    internal bool CatVisible => Native.IsWindowVisible(cat.Handle);
    Frame frame;
    int lastFrame, lastPointer;
    bool stalled, showingDot, toggleYarn;
    double pointerScale;

    public OverlayWindows()
    {
        owner = new Thread(Run) { IsBackground = true, Name = "cat windows" };
        owner.SetApartmentState(ApartmentState.STA);
        owner.Start();
        try { WaitForCompletion(); }
        catch { Dispose(); throw; }
    }

    void WaitForCompletion()
    {
        complete.WaitOne();
        if (failure != null) throw new InvalidOperationException("Cat Cursor window failed", failure);
    }

    // The handle stays open until the owner has exited. Wait for messages
    // and the single producer together, even when the cat is resting.
    unsafe void Run()
    {
        const uint QS_ALLINPUT = 0x1cff, MWMO_INPUTAVAILABLE = 4;
        try
        {
            cat = new Layer(false);
            IntPtr signal = request.SafeWaitHandle.DangerousGetHandle();
            lastFrame = Environment.TickCount;
            complete.Set();
            while (!closing)
            {
                uint result = Native.MsgWaitForMultipleObjectsEx(1, (IntPtr)(&signal), 200, QS_ALLINPUT, MWMO_INPUTAVAILABLE);
                if (result == uint.MaxValue) throw new System.ComponentModel.Win32Exception();
                if (closing) break;
                while (Native.PeekMessage(out var msg, IntPtr.Zero, 0, 0, 1))
                {
                    Native.TranslateMessage(ref msg);
                    Native.DispatchMessage(ref msg);
                }
                if (result == 0) { Present(); complete.Set(); }
                else if (Expired(lastFrame, Environment.TickCount)) Suspend();
            }
        }
        catch (Exception e) { failure = e; }
        finally { complete.Set(); yarn.Remove(); cat?.Dispose(); }
    }

    internal static bool Expired(int started, int now) => unchecked((uint)(now - started)) >= 1000;

    public Surface CatCanvas(double scale, double fullScale)
    {
        Surface.Resize(ref canvas, Layer.CatSize(fullScale), Layer.CatSize(scale));
        return canvas;
    }

    public void Show(Frame next)
    {
        frame = next;
        request.Set();
        WaitForCompletion();
    }

    void Suspend()
    {
        if (stalled) return;
        stalled = true;
        cat.Hide();
        yarn.Hide();
        UpdatePointer(0, false);
    }

    void Present()
    {
        int now = Environment.TickCount;
        toggleYarn ^= frame.toggleYarn;
        if (Expired(frame.started, now)) { Suspend(); return; }
        lastFrame = now;
        stalled = false;
        bool ok = cat.Present(canvas, frame.left, frame.top, frame.alpha);
        if (frame.raise) cat.Raise();
        if (toggleYarn) { if (yarn.Present) yarn.Remove(); else yarn.Toss(); toggleYarn = false; }
        yarn.Step(frame.dt, frame.pointer, frame.held, frame.away);
        HasYarn = yarn.Present; Moving = yarn.Moving;
        UpdatePointer(ok ? frame.pointerScale : 0, ok && frame.dot);
    }

    void UpdatePointer(double scale, bool dot)
    {
        // Reapply occasionally after theme changes. Restore the arrow if
        // presentation failed, even when the drawing thread is still blocked.
        int now = Environment.TickCount;
        if (pointerScale == scale && showingDot == dot &&
            (scale == 0 || unchecked((uint)(now - lastPointer)) < 2000)) return;
        if (scale == 0) SystemPointer.Restore(); else SystemPointer.Replace(dot, scale);
        pointerScale = scale; showingDot = dot; lastPointer = now;
    }

    public void Dispose()
    {
        closing = true;
        request.Set();
        owner.Join();
        complete.Dispose(); request.Dispose(); canvas?.Dispose();
    }
}

/// Hears clicks and scrolling anywhere on the screen. It never registers for the keyboard.
sealed class Ears : NativeWindow, IDisposable
{
    public int left, right, other, events; public double scroll; public bool scrollMixed;
    readonly byte[] buf = new byte[128];
    public Ears()
    {
        CreateHandle(new CreateParams { Parent = (IntPtr)(-3) });
        Native.RegisterRawInputDevices(new[] { new Native.RAWDEVICE { page = 1, usage = 2, flags = 0x100, target = Handle } }, 1, 8 + IntPtr.Size);
    }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0xFF)
        {
            int n = buf.Length, head = 8 + 2 * IntPtr.Size;
            if (Native.GetRawInputData(m.LParam, 0x10000003, buf, ref n, head) > 0 && BitConverter.ToInt32(buf, 0) == 0)
            {
                events++; int f = BitConverter.ToUInt16(buf, head + 4); short d = BitConverter.ToInt16(buf, head + 6);
                if ((f & 1) != 0) left++; if ((f & 4) != 0) right++; if ((f & 0x10) != 0) other++;
                if ((f & 0x400) != 0 && d != 0)
                {
                    // A tilt wheel scrolls sideways. Only vertical input
                    // can cause an up/down paw stroke.
                    scrollMixed |= scroll * d < 0;
                    scroll += d / 120.0 * 6;
                }
            }
        }
        base.WndProc(ref m);
    }
    public void Dispose() => DestroyHandle();
}

/// Typing is cancelled by mouse activity. Full-screen and secure desktops
/// suspend all interaction, including the input that would normally wake us.
sealed class OverlayVisibility
{
    const int ReturnsPerLeap = 5;
    const double LeapInterval = 60, FadeSeconds = .24;
    int typingReturns;
    double cooldown, fadeFrom, fadeTime;
    P2 typingOrigin;
    public bool ShowPointer { get; private set; } = true;

    public bool Away { get; private set; }
    public bool Typing { get; private set; }
    public double Alpha { get; private set; }
    public bool Enter { get; private set; }
    public OverlayVisibility(bool visible) { Alpha = visible ? 1 : 0; }
    public void Rescale(double ratio) => typingOrigin *= ratio;

    // The message queue was drained before polling full-screen status. On
    // return keep live position and held buttons, discard the old batch.
    public void DiscardPendingInput(ref MouseSample m)
    {
        if (!Away) return;
        m.leftClicks = m.rightClicks = m.otherClicks = 0;
        m.scroll = 0; m.scrollMixed = m.typed = false; m.volume = null;
    }

    public void Step(double dt, Follower f, MouseSample m, bool away, bool hideTyping, bool rawInput, bool moved = false)
    {
        cooldown = Math.Max(0, cooldown - dt);
        bool wasTyping = Typing;
        bool wasHidden = Away || Typing;
        // Keep the pointer usable on the first nudge. Only a displacement
        // from the hide position counts as a new visit from the cat.
        bool nudged = rawInput || moved;
        bool tiny = wasTyping && Alpha == 0 &&
            M.hypot(m.p.x - typingOrigin.x, m.p.y - typingOrigin.y) < 4;
        if (away || Away || !hideTyping || (nudged && !tiny) || m.direct || m.scrollMixed) Typing = false;
        else if (m.typed && (f.idle > .3 || f.Entering || Alpha < 1)) Typing = true;
        else if (f.calm > 30 && f.anim.act == Act.play) Typing = false;
        if (Typing && !wasTyping) typingOrigin = m.p;
        if (!Typing || nudged) ShowPointer = true;
        else if (m.typed) ShowPointer = false;

        bool hidden = away || Typing;
        if (hidden && !wasHidden) { f.RememberSpot(); f.CancelEntry(); }
        if (away && !Away) f.Suspend();
        Away = away;

        Enter = false;
        if (hidden)
        {
            double next = Alpha * Math.Exp(-10 * dt);
            Alpha = next <= .01 ? 0 : next;
            return;
        }

        if (Alpha == 0)
        {
            // Only movement after a complete typing hide counts. Direct
            // input and partial fades must not consume a scheduled leap.
            Enter = !wasTyping;
            if (wasTyping && hideTyping && moved && !m.direct && !m.scrollMixed)
            {
                typingReturns = Math.Min(ReturnsPerLeap, typingReturns + 1);
                if (typingReturns == ReturnsPerLeap && cooldown == 0)
                {
                    Enter = true; typingReturns = 0; cooldown = LeapInterval;
                }
            }
            if (Enter) { Alpha = 1; return; }
            f.Reappear(m.p);
        }
        if (Alpha == 1) return;
        // Start from the current opacity if a keystroke or mouse movement
        // reversed a fade. Don't charge the first frame for the idle wait.
        if (wasHidden) { fadeFrom = Alpha; fadeTime = 0; }
        fadeTime += wasHidden ? Math.Min(dt, 1.0 / 60) : dt;
        double u = Math.Min(1, fadeTime / FadeSeconds);
        Alpha = fadeFrom + (1 - fadeFrom) * u * u * (3 - 2 * u);
    }
}

// Only exposed monitor edges constrain the cat. Check the adjacent pixel
// at the pointer's height/width, so partially overlapping displays work.
sealed class MonitorArea
{
    Native.RECT bounds;
    bool valid, multiple;

    public bool Contains(Native.POINT p) => valid &&
        p.x >= bounds.l && p.x < bounds.r && p.y >= bounds.t && p.y < bounds.b;

    public double Refresh(Native.POINT p)
    {
        var monitor = Native.MonitorFromPoint(p, 2);
        var info = new Native.MONITORINFO { size = 40 };
        valid = monitor != IntPtr.Zero && Native.GetMonitorInfo(monitor, ref info);
        bounds = info.all;
        multiple = Native.GetSystemMetrics(80) > 1;  // SM_CMONITORS
        return Native.Scale(p);
    }

    static bool Adjacent(int x, int y) =>
        Native.MonitorFromPoint(new Native.POINT { x = x, y = y }, 0) != IntPtr.Zero;

    public ScreenArea Limits(Native.POINT p, double dpi, double size) =>
        valid ? Limits(bounds, p, dpi, size, multiple ? Adjacent : null) : default;

    // The Win32 rectangle has an exclusive right and bottom. Convert to
    // the same signed logical coordinates used by the mouse samples.
    internal static ScreenArea Limits(Native.RECT bounds, Native.POINT p,
        double dpi, double size, Func<int, int, bool> adjacent)
    {
        double l = bounds.l / dpi, r = (bounds.r - 1) / dpi;
        double t = -bounds.t / dpi, b = (1 - bounds.b) / dpi;
        if (adjacent != null)
        {
            double margin = 150 * size * dpi;
            if (p.x - bounds.l < margin && adjacent(bounds.l - 1, p.y)) l = double.NegativeInfinity;
            if (bounds.r - p.x < margin && adjacent(bounds.r, p.y)) r = double.PositiveInfinity;
            if (p.y - bounds.t < margin && adjacent(p.x, bounds.t - 1)) t = double.PositiveInfinity;
            if (bounds.b - p.y < margin && adjacent(p.x, bounds.b)) b = double.NegativeInfinity;
        }
        return new ScreenArea(l, b, r, t);
    }
}

/// The render loop owns all state. A slow audio driver can delay its
/// next sample but cannot block drawing or accumulate a queue of work.
sealed class VolumeWatch
{
    readonly Func<Task<float?>> sample;
    Task<float?> pending;
    float? previous;
    bool discard;

    public VolumeWatch() : this(() => Task.Run(SystemVolume.Read)) { }
    internal VolumeWatch(Func<Task<float?>> sample) { this.sample = sample; }

    // Keep ownership of an unfinished query across visibility changes
    // and overlay restarts. Its value predates the new session.
    public void Suspend()
    {
        previous = null;
        discard = pending != null;
    }

    public float? Step(bool due, bool away)
    {
        float? changed = null;
        if (away) Suspend();
        if (pending != null && pending.IsCompleted)
        {
            if (pending.IsFaulted) _ = pending.Exception;
            if (!discard)
            {
                float? value = pending.Status == TaskStatus.RanToCompletion ? pending.Result : null;
                if (value is float a && previous is float b && Math.Abs(a - b) > .004f) changed = a;
                previous = value;
            }
            pending = null;
            discard = false;
        }
        if (due && !away && pending == null) pending = sample();
        return changed;
    }
}

/// The cat on the screen. Runs on its own thread, so a busy settings window never makes it stutter.
sealed class Overlay
{
    readonly Model model;
    readonly VolumeWatch volume = new VolumeWatch();
    readonly object lifecycle = new object();
    Thread thread;
    volatile bool stop;
    bool restart;
    int yarnToggles;
    public Follower follower;
    public volatile bool HasYarn;
    /// Self-test only: replaces the real mouse, and sees every finished frame.
    public Func<double, MouseSample?> script;
    public Func<Hearing> hearing;
    public Action<double, Surface, Follower> watch;
    public Action done;
    public Exception failed;

    public Overlay(Model m) { model = m; }
    public void Start()
    {
        lock (lifecycle)
        {
            if (thread != null) { restart = stop; return; }
            StartThread();
        }
    }

    // Only start a replacement after the previous loop has released its
    // windows and pointer, even if the driver took longer than Stop's timeout.
    void StartThread()
    {
        stop = restart = false;
        failed = null;
        thread = new Thread(Run) { IsBackground = true, Name = "cat" };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
    }
    void Run()
    {
        try { Loop(); }
        catch (Exception e)
        {
            failed = e;
            if (script == null) { SystemPointer.Restore(true); Program.Oops(e); }
        }
        finally
        {
            lock (lifecycle)
            {
                SystemPointer.Restore();
                thread = null;
                if (restart) StartThread();
            }
        }
    }

    public void Stop()
    {
        Thread closing;
        lock (lifecycle)
        {
            restart = false;
            closing = thread;
            if (closing == null) return;
            stop = true;
        }
        if (Thread.CurrentThread != closing && !closing.Join(3000))
        {
            lock (lifecycle) if (thread == closing) SystemPointer.Restore();
        }
    }
    public void ToggleYarn() => Interlocked.Increment(ref yarnToggles);

    static bool Down(int key) => (Native.GetAsyncKeyState(key) & 0x8000) != 0;

    void Loop()
    {
        bool timer = Native.timeBeginPeriod(1) == 0;
        try { RenderLoop(); }
        finally
        {
            volume.Suspend();
            if (timer) Native.timeEndPeriod(1);
            HasYarn = false;
        }
    }

    // No fixed startup delay after idle. WM_INPUT wakes the render thread.
    static void WaitForMouse(uint ms)
    {
        const uint QS_RAWINPUT = 0x0400, MWMO_INPUTAVAILABLE = 0x0004;
        if (Native.MsgWaitForMultipleObjectsEx(0, IntPtr.Zero, ms, QS_RAWINPUT, MWMO_INPUTAVAILABLE) == uint.MaxValue)
            Thread.Sleep((int)ms);
    }

    void BeginEntry(Native.POINT at, P2 pointer, double scale)
    {
        var monitor = Native.MonitorFromPoint(at, 1); var info = new Native.MONITORINFO { size = 40 };
        if (monitor != IntPtr.Zero && Native.GetMonitorInfo(monitor, ref info))
            follower.Enter(pointer, info.work.l / scale, info.work.r / scale);
        else follower.Enter(pointer, double.NegativeInfinity, double.PositiveInfinity);
    }

    void RenderLoop()
    {
        using (var windows = new OverlayWindows()) using (var ears = new Ears())
        {
            float? previousHeading = follower?.facing;
            follower = new Follower();
            if (previousHeading.HasValue) follower.anim.heading = previousHeading.Value;
            var visibility = new OverlayVisibility(script != null);
            var monitor = new MonitorArea();
            var previousScriptPoint = default(P2);
            Native.GetCursorPos(out var at); double S = Native.Scale(at), before = 0, slow = 1, scripted = 0;
            follower.jump(new P2(at.x / S + 60, -at.y / S + 30));
            bool menu = false, away = false, swapped = false, deaf = false;
            uint lastInput = 0;
            string toy = model.set.toy;
            follower.toy = Toys.Read(toy);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!stop)
            {
                var frame = new OverlayWindows.Frame { started = Environment.TickCount };
                while (Native.PeekMessage(out var msg, IntPtr.Zero, 0, 0, 1)) { Native.TranslateMessage(ref msg); Native.DispatchMessage(ref msg); }
                double now = clock.Elapsed.TotalSeconds, dt = Math.Max(0.001, Math.Min(0.05, now - before)); before = now; slow += dt;
                var previousPoint = at;
                if (Native.GetCursorPos(out var spot)) at = spot;       // refused on the permission screen: stay where we were

                bool poll = slow > .2;
                bool changedScreen = script == null && !monitor.Contains(at);
                if (poll || changedScreen)
                {
                    double s2 = monitor.Refresh(at);
                    if (s2 != S)
                    {
                        follower.Rescale(S / s2);
                        visibility.Rescale(S / s2);
                        S = s2;
                    }
                }
                if (poll)     // things that only need checking a few times a second
                {
                    slow = 0; swapped = Native.GetSystemMetrics(23) != 0;
                    var gt = new Native.GUITHREAD { size = System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.GUITHREAD)) };
                    menu = Native.GetGUIThreadInfo(0, ref gt) && (gt.flags & 0x14) != 0;
                    away = script == null && Native.Fullscreen();       // a full-screen game, including borderless windows
                    var hears = hearing?.Invoke() ?? (script == null ? Reach.Now() : Hearing.all);
                    deaf = hears != Hearing.all;
                    away |= hears == Hearing.elsewhere;
                    frame.raise = !away; // The taskbar comes forward whenever it is used.
                }
                // Something was typed if Windows saw input and the mouse did nothing. No key is ever read.
                // Windows hides clicks in administrator programs from us, so there the guess would be wrong.
                var li = new Native.LASTINPUT { size = 8 }; Native.GetLastInputInfo(ref li); bool typed = li.time != lastInput && ears.events == 0; lastInput = li.time;
                MouseSample m;
                if (script != null) { scripted += dt; if (!(script(scripted) is MouseSample x)) { done?.Invoke(); return; } m = x; }
                else
                {
                    m = new MouseSample { p = new P2(at.x / S, -at.y / S), left = Down(swapped ? 2 : 1), right = Down(swapped ? 1 : 2), other = Down(4), leftClicks = swapped ? ears.right : ears.left, rightClicks = swapped ? ears.left : ears.right, otherClicks = ears.other, scroll = ears.scroll, scrollMixed = ears.scrollMixed, volume = volume.Step(poll, away), small = menu, typed = typed };
                }
                bool moved = script == null ? at.x != previousPoint.x || at.y != previousPoint.y :
                    m.p.x != previousScriptPoint.x || m.p.y != previousScriptPoint.y;
                if (script != null) previousScriptPoint = m.p;
                bool rawInput = script == null && ears.events > 0;
                ears.left = ears.right = ears.other = ears.events = 0; ears.scroll = 0; ears.scrollMixed = false;

                double k = model.set.size / 100;
                if (script == null && (poll || moved || changedScreen || k != follower.size))
                    follower.screen = monitor.Limits(at, S, k);
                follower.size = k; follower.allowSleep = model.set.naps;
                if (toy != model.set.toy) { toy = model.set.toy; follower.toy = Toys.Read(toy); }
                visibility.DiscardPendingInput(ref m);
                visibility.Step(dt, follower, m, away, !deaf && model.set.hideTyping, rawInput, moved);
                var was = follower.pos;
                if (!visibility.Away)
                {
                    if (visibility.Enter) BeginEntry(at, m.p, S);
                    follower.step(dt, m);
                    if (script == null && follower.cue is Act cue) model.Sound(cue);
                }

                if (stop) break;
                frame.pointerScale = script == null && model.set.hidePointer && !away ? S : 0;
                frame.dot = frame.pointerScale > 0 && model.set.showDot && visibility.ShowPointer;
                frame.pointer = at; frame.held = m.left; frame.away = away; frame.dt = dt;
                Surface canvas = null;
                if (visibility.Alpha > 0 && !windows.Suspended)
                {
                    double z = S * k * follower.shrink, x0 = follower.pos.x * S - Rig.OriginX * z, y0 = -follower.pos.y * S + Rig.OriginY * z;
                    int left = (int)Math.Floor(x0), bottom = (int)Math.Ceiling(y0);
                    canvas = windows.CatCanvas(z, S * k);
                    Still.Live(canvas, follower.anim, model.Current, (float)z, (float)((left - x0) / z), (float)((y0 - bottom) / z));
                    frame.left = left; frame.top = bottom - canvas.View.Height;
                    frame.alpha = visibility.Alpha * model.set.opacity;
                }
                if (stop) break;
                frame.toggleYarn = (Interlocked.Exchange(ref yarnToggles, 0) & 1) != 0;
                windows.Show(frame);
                HasYarn = windows.HasYarn;
                if (canvas != null) watch?.Invoke(scripted, canvas, follower);

                // The page moves even when the pointer is stationary, so
                // keep paw strokes on the active display refresh schedule.
                var action = follower.anim.act;
                bool resting = action == Act.idle || action == Act.sit || action == Act.sleep;
                bool quiet = resting && follower.anim.t > .4f && follower.idle > 1.5 && M.hypot(follower.pos.x - was.x, follower.pos.y - was.y) < 0.05 && !windows.Moving;
                if (script != null) Thread.Sleep(8);
                else if (windows.Suspended || (away && visibility.Alpha == 0)) Thread.Sleep(50); // batch input while hidden
                else if (visibility.Alpha == 0 || (quiet && action == Act.sleep && follower.idle > 45)) WaitForMouse(55);
                else if (quiet) WaitForMouse(26);
                else if (Native.DwmFlush() != 0) Thread.Sleep(15);
            }
        }
    }
}

/// A ball of yarn that lives on the screen. Drag it, throw it, or let the cat bump into it. Screen pixels, y down.
sealed class Yarn
{
    sealed class Ball : Layer
    {
        public Action grab, away; public Ball() : base(true) { }
        protected override void WndProc(ref Message m) { if (m.Msg == 0x201) grab(); else if (m.Msg == 0x204) { away(); return; } base.WndProc(ref m); }
    }
    Ball win; Surface canvas; double x, y, vx, vy, spin, lx, ly, S = 1; bool grabbed, gone, red, paused;
    const double R = 17;
    public bool Present => win != null;
    public bool Moving => win != null && (grabbed || M.hypot(vx, vy) > 3);

    public void Toss()
    {
        Native.GetCursorPos(out var p); S = Native.Scale(p); gone = false;
        if (win == null) win = new Ball { grab = () => { grabbed = true; vx = vy = 0; }, away = () => gone = true };
        x = lx = p.x; y = ly = p.y; vx = M.random(380, 620) * (M.random(0, 1) < 0.5 ? 1 : -1) * S; vy = M.random(-300, 300) * S;
        if (!paused) { Paint(); win.Raise(); }
    }
    public void Hide() { grabbed = false; win?.Hide(); }
    public void Remove() { win?.Dispose(); win = null; canvas?.Dispose(); canvas = null; grabbed = false; }

    public void Step(double dt, Native.POINT p, bool held, bool away)
    {
        if (paused != away)
        {
            paused = away; grabbed = false; lx = p.x; ly = p.y;
            if (paused) Hide();
        }
        if (paused) return;
        if (win == null) return;
        if (gone) { Remove(); return; }
        double px = (p.x - lx) / dt, py = (p.y - ly) / dt, r = R * S; lx = p.x; ly = p.y; bool was = Moving;
        if (grabbed)
        {
            if (held) { vx += (px - vx) * 0.35; vy += (py - vy) * 0.35; spin += (p.x - x) / r; x = p.x; y = p.y; }
            else { grabbed = false; double s = M.hypot(vx, vy), top = 1600 * S; if (s > top) { vx *= top / s; vy *= top / s; } }
        }
        else
        {
            double ox = x - p.x, oy = y - p.y, d = M.hypot(ox, oy), sp = M.hypot(px, py);
            if (!held && d < r + 4 && sp > 420 * S) { double n = Math.Max(d, 1), push = Math.Min(700 * S, sp * 0.45); vx = ox / n * push * 0.4 + px / sp * push; vy = oy / n * push * 0.4 + py / sp * push; }
            x += vx * dt; y += vy * dt; spin += vx * dt / r; double f = Math.Exp(-1.5 * dt); vx *= f; vy *= f;
            if (M.hypot(vx, vy) < 3) vx = vy = 0;
            var i = new Native.MONITORINFO { size = 40 }; Native.GetMonitorInfo(Native.MonitorFromPoint(new Native.POINT { x = (int)x, y = (int)y }, 2), ref i); var b = i.work;
            if (x < b.l + r) { x = b.l + r; vx = Math.Abs(vx) * 0.7; } if (x > b.r - r) { x = b.r - r; vx = -Math.Abs(vx) * 0.7; }
            if (y < b.t + r) { y = b.t + r; vy = Math.Abs(vy) * 0.7; } if (y > b.b - r) { y = b.b - r; vy = -Math.Abs(vy) * 0.7; }
        }
        if (!win.Visible || Moving || was || red != Model.Red) Paint();
    }
    void Paint()
    {
        red = Model.Red; int n = (int)(64 * S); Surface.Resize(ref canvas, n, n); var c = canvas; c.Clear();
        using (var g = Graphics.FromImage(c.bmp)) using (var gold = new SolidBrush(Style.Rgb(red ? "C23A54" : "E5B437"))) using (var ground = new SolidBrush(Color.FromArgb(36, 0, 0, 0)))
        using (var white = new Pen(Color.White, 4.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round }) using (var thread = new Pen(gold, 2) { StartCap = LineCap.Round, EndCap = LineCap.Round }) using (var dark = new Pen(Style.Rgb(red ? "8E2239" : "B98A1E"), 1.1f)) using (var clip = new GraphicsPath())
        {
            Effects.Setup(g, n, (float)S); const float r = 16;
            g.FillEllipse(ground, 20, 11, 34, 11);
            g.DrawBezier(white, 38, 18, 48, 8, 52, 22, 61, 15); g.FillEllipse(Brushes.White, 32 - r - 1.8f, 32 - r - 1.8f, 2 * r + 3.6f, 2 * r + 3.6f); g.DrawBezier(thread, 38, 18, 48, 8, 52, 22, 61, 15);
            g.FillEllipse(gold, 32 - r, 32 - r, 2 * r, 2 * r);
            clip.AddEllipse(32 - r + 0.4f, 32 - r + 0.4f, 2 * r - 0.8f, 2 * r - 0.8f); g.SetClip(clip);
            foreach (var (turn, lines) in new[] { (0.5, 5), (-1.0, 4), (2.2, 4) })
            {
                var st = g.Save(); g.TranslateTransform(32, 32); g.RotateTransform((float)((turn - spin) * 57.29578));
                for (int i = 0; i < lines; i++) { float q = 3 + i * 3.2f; g.DrawBezier(dark, -r, q - 5, -r / 3, q + 3, r * 0.23f, q + 3.7f, r * 0.7f, q - 3); }
                g.Restore(st);
            }
        }
        win.Present(c, (int)(x - n / 2.0), (int)(y - n / 2.0), 1);
    }
}
