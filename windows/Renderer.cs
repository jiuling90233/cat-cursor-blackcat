using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

/// A picture in memory that both the GPU copy and GDI+ can write to. Premultiplied, top row first.
sealed class Surface : IDisposable
{
    public readonly int w, h; public readonly IntPtr bits, dc; public readonly Bitmap bmp;
    // w and h always describe the backing bitmap and its row pitch.
    // Only the upper-left View is rendered and presented this frame.
    public Size View { get; private set; }
    readonly IntPtr dib, old;
    // The overlay and the settings preview can draw at the same time.
    // Scratch geometry belongs to the current canvas, never to the shared GPU.
    RigFrame frame;
    bool disposed;
    public RigFrame LiveFrame
    {
        get { CheckAlive(); return frame ??= new RigFrame(); }
    }

    public static bool Resize(ref Surface current, int w, int h) =>
        Resize(ref current, new Size(w, h), new Size(w, h));

    // A menu changes the visible size every frame. Retain the full-size
    // bitmap until the user's scale or the display DPI actually changes.
    public static bool Resize(ref Surface current, Size backing, Size view)
    {
        if (view.Width <= 0 || view.Height <= 0 || view.Width > backing.Width || view.Height > backing.Height)
            throw new ArgumentOutOfRangeException(nameof(view));
        if (current != null && !current.disposed && current.w == backing.Width && current.h == backing.Height)
        {
            current.View = view;
            return false;
        }
        var next = new Surface(backing.Width, backing.Height) { View = view };
        if (current != null)
        {
            next.frame = current.frame;
            current.Dispose();
        }
        current = next;
        return true;
    }

    public Surface(int w, int h)
    {
        if (w <= 0 || h <= 0 || (long)w * h > int.MaxValue / 4)
            throw new ArgumentOutOfRangeException(w <= 0 ? nameof(w) : nameof(h));
        this.w = w; this.h = h; View = new Size(w, h);
        dc = Native.CreateCompatibleDC(IntPtr.Zero);
        if (dc == IntPtr.Zero) throw new InvalidOperationException("Windows could not create a drawing context");
        try
        {
            var bi = new Native.BITMAPINFO { size = 40, w = w, h = -h, planes = 1, bpp = 32 };
            dib = Native.CreateDIBSection(dc, ref bi, 0, out bits, IntPtr.Zero, 0);
            if (dib == IntPtr.Zero) throw new InvalidOperationException("Windows could not make a picture of " + w + " x " + h);
            old = Native.SelectObject(dc, dib);
            if (old == IntPtr.Zero) throw new InvalidOperationException("Windows could not select the drawing surface");
            bmp = new Bitmap(w, h, w * 4, PixelFormat.Format32bppPArgb, bits);
        }
        catch { Dispose(); throw; }
    }
    public void CheckAlive() { if (disposed) throw new ObjectDisposedException(nameof(Surface)); }
    public unsafe void Clear() { CheckAlive(); var p = (uint*)bits; for (int i = 0; i < w * h; i++) p[i] = 0; }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true; frame = null;
        bmp?.Dispose();
        if (old != IntPtr.Zero) Native.SelectObject(dc, old);
        if (dib != IntPtr.Zero) Native.DeleteObject(dib);
        Native.DeleteDC(dc);
    }
}

/// Draws the cat with Direct3D 11, which every Windows 10 and 11 has. Without a graphics card it falls back to the processor.
sealed unsafe class Renderer
{
    static Renderer shared; static readonly object gate = new object();
    public static Renderer Shared { get { lock (gate) return shared ?? (shared = new Renderer()); } }
    public bool Software { get; private set; }

    IntPtr dev, ctx, vs, ps, cbU, cbP;
    sealed class Target { public int w, h; public IntPtr tex, rtv, staging; public long used; }
    readonly List<Target> targets = new List<Target>(); long clock;

    [StructLayout(LayoutKind.Sequential)] struct Tex2D { public int w, h, mips, array, format, sampleCount, sampleQuality, usage, bind, cpu, misc; }
    [StructLayout(LayoutKind.Sequential)] struct Buf { public int size, usage, bind, cpu, misc, stride; }
    [StructLayout(LayoutKind.Sequential)] struct Mapped { public IntPtr data; public int row, depth; }
    [StructLayout(LayoutKind.Sequential)] struct Viewport { public float x, y, w, h, min, max; }
    [StructLayout(LayoutKind.Sequential)] struct Box { public uint left, top, front, right, bottom, back; }

    [DllImport("d3d11.dll")] static extern int D3D11CreateDevice(IntPtr adapter, int type, IntPtr sw, uint flags, IntPtr levels, uint nLevels, uint sdk, out IntPtr dev, out int level, out IntPtr ctx);
    [DllImport("d3dcompiler_47.dll")] static extern int D3DCompile(byte[] src, IntPtr n, string name, IntPtr defines, IntPtr include, string entry, string target, uint f1, uint f2, out IntPtr code, out IntPtr errors);

    static void* Fn(IntPtr o, int i) => (*(void***)o)[i];
    static void Ok(int hr, string what) { if (hr < 0) throw new InvalidOperationException(what + " failed (0x" + hr.ToString("X8") + ")"); }
    static void Release(ref IntPtr p) { if (p != IntPtr.Zero) { Marshal.Release(p); p = IntPtr.Zero; } }

    Renderer() { Create(); }
    void Create()
    {
        // 1 = graphics card, 5 = WARP, Windows' own software renderer
        int hr = D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, 0x20, IntPtr.Zero, 0, 7, out dev, out _, out ctx);
        Software = hr < 0;
        if (hr < 0) Ok(D3D11CreateDevice(IntPtr.Zero, 5, IntPtr.Zero, 0x20, IntPtr.Zero, 0, 7, out dev, out _, out ctx), "Starting Direct3D 11");
        try
        {
            vs = Shader(12, "vs", "vs_4_0");
            ps = Shader(15, "fs", "ps_4_0");
            cbU = Buffer(sizeof(Uniforms)); cbP = Buffer(sizeof(Prim) * RigFrame.MaxPrimitives);
        }
        catch { ReleaseDevice(); throw; }
    }
    void ReleaseDevice()
    {
        foreach (var t in targets) Free(t);
        targets.Clear(); Release(ref cbU); Release(ref cbP); Release(ref vs); Release(ref ps); Release(ref ctx); Release(ref dev);
    }
    static IntPtr Ptr(IntPtr blob) => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)Fn(blob, 3))(blob);
    static IntPtr Size(IntPtr blob) => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)Fn(blob, 4))(blob);
    IntPtr Shader(int slot, string entry, string target)
    {
        var assembly = Assembly.GetExecutingAssembly();
        using (var stream = assembly.GetManifestResourceStream("cat." + entry + ".cso"))
        {
            if (stream != null)
            {
                using (var reader = new BinaryReader(stream))
                {
                    var bytes = reader.ReadBytes(checked((int)stream.Length));
                    fixed (byte* p = bytes) return CreateShader(slot, (IntPtr)p, (IntPtr)bytes.Length, target);
                }
            }
        }
        // The build machine may only have the .NET SDK. In that case
        // compile the embedded source with the same optimization level.
        byte[] src;
        using (var reader = new BinaryReader(assembly.GetManifestResourceStream("cat.hlsl")))
            src = reader.ReadBytes(checked((int)reader.BaseStream.Length));
        int hr = D3DCompile(src, (IntPtr)src.Length, "cat.hlsl", IntPtr.Zero, IntPtr.Zero, entry, target, 1 << 15, 0, out var code, out var err);
        try
        {
            if (hr < 0) throw new InvalidOperationException("Shader: " + (err == IntPtr.Zero ? hr.ToString("X8") : Marshal.PtrToStringAnsi(Ptr(err))));
            return CreateShader(slot, Ptr(code), Size(code), target);
        }
        finally { Release(ref err); Release(ref code); }
    }
    IntPtr CreateShader(int slot, IntPtr data, IntPtr length, string target)
    {
        IntPtr result;
        Ok(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, IntPtr, IntPtr*, int>)Fn(dev, slot))(dev, data, length, IntPtr.Zero, &result), target);
        return result;
    }
    IntPtr Buffer(int size)
    {
        var d = new Buf { size = (size + 15) / 16 * 16, bind = 4 }; IntPtr p;
        Ok(((delegate* unmanaged[Stdcall]<IntPtr, Buf*, IntPtr, IntPtr*, int>)Fn(dev, 3))(dev, &d, IntPtr.Zero, &p), "Buffer"); return p;
    }
    static void Free(Target t) { Release(ref t.rtv); Release(ref t.tex); Release(ref t.staging); }
    Target For(int w, int h)
    {
        Target t = null;
        foreach (var item in targets)
            if (item.w == w && item.h == h) { t = item; break; }
        if (t == null)
        {
            if (targets.Count >= 6) { targets.Sort((a, b) => a.used.CompareTo(b.used)); Free(targets[0]); targets.RemoveAt(0); }
            t = new Target { w = w, h = h }; IntPtr p;
            var make = (delegate* unmanaged[Stdcall]<IntPtr, Tex2D*, IntPtr, IntPtr*, int>)Fn(dev, 5);
            var d = new Tex2D { w = w, h = h, mips = 1, array = 1, format = 87, sampleCount = 1, bind = 0x20 };       // BGRA, render target
            try
            {
                Ok(make(dev, &d, IntPtr.Zero, &p), "Texture"); t.tex = p;
                d.usage = 3; d.bind = 0; d.cpu = 0x20000; // staging, readable
                Ok(make(dev, &d, IntPtr.Zero, &p), "Readback texture"); t.staging = p;
                Ok(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, IntPtr*, int>)Fn(dev, 9))(dev, t.tex, IntPtr.Zero, &p), "Render target"); t.rtv = p;
                targets.Add(t);
            }
            catch { Free(t); throw; }
        }
        t.used = ++clock; return t;
    }

    /// Fills the surface with one frame. `ox`, `oy` is the canvas point at the bottom left corner.
    public void Draw(RigFrame f, Surface to, float scale, float ox = 0, float oy = 0)
    {
        lock (this)
        {
            to.CheckAlive();
            if (dev == IntPtr.Zero) Create();
            if (Try(f, to, scale, ox, oy)) return;
            // A device lost during readback can be rebuilt once per draw.
            ReleaseDevice();
            Create();
            if (!Try(f, to, scale, ox, oy)) throw new InvalidOperationException("The graphics driver stopped responding");
        }
    }
    // The shader blends capsules by a smooth minimum. Its distance can
    // decrease by at most the largest blend radius, regardless of count.
    // Include all shadow endpoints and the control point of each whisker.
    struct Extent
    {
        float left, bottom, right, top, feather;
        public Extent(float far)
        {
            left = bottom = far; right = top = -far; feather = 0;
        }
        void Include(float x, float y, float r)
        {
            if (x-r < left) left = x-r;
            if (y-r < bottom) bottom = y-r;
            if (x+r > right) right = x+r;
            if (y+r > top) top = y+r;
        }
        public void Add(ref Prim p)
        {
            Include(p.a.x, p.a.y, p.a.w);
            Include(p.b.x, p.b.y, p.b.w);
            if (p.info.x == (float)Part.whisker)
                Include(p.a.x + p.up.x, p.a.y + p.up.y, p.a.w);
            else
            {
                Include(p.sh.x, p.sh.y, p.a.w);
                Include(p.sh.z, p.sh.w, p.b.w);
                if (p.up.w > feather) feather = p.up.w;
            }
        }
        public V4 Pixels(float scale, int height)
        {
            // Shadows fade across 9 units after a blend radius of 6.
            // Two physical pixels cover the AA kernel even on a tiny cat.
            float margin = Math.Max(15, feather + 1) * scale + 2;
            return new V4(left*scale - margin, height - top*scale - margin,
                          right*scale + margin, height - bottom*scale + margin);
        }
    }
    bool Try(RigFrame f, Surface to, float scale, float ox, float oy)
    {
        var u = f.u; int n = Math.Min(RigFrame.MaxPrimitives, f.prims.Count);
        var view = to.View;
        u.view.x = scale; u.view.y = view.Height; u.view.z = n; u.headC.x -= ox; u.headC.y -= oy;
        Prim* pr = stackalloc Prim[RigFrame.MaxPrimitives];
        var box = new Extent(float.MaxValue);
        for (int i = 0; i < n; i++)
        {
            var q = f.prims[i];
            q.a.x -= ox; q.a.y -= oy; q.b.x -= ox; q.b.y -= oy; q.sh.x -= ox; q.sh.y -= oy; q.sh.z -= ox; q.sh.w -= oy; pr[i] = q;
            box.Add(ref q);
        }
        u.bounds = box.Pixels(scale, view.Height);
        Target t; try { t = For(to.w, to.h); } catch (InvalidOperationException) { return false; }
        var update = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, IntPtr, void*, uint, uint, void>)Fn(ctx, 48);
        update(ctx, cbU, 0, IntPtr.Zero, &u, 0, 0); update(ctx, cbP, 0, IntPtr.Zero, pr, 0, 0);
        IntPtr rtv = t.rtv; IntPtr* cbs = stackalloc IntPtr[2]; cbs[0] = cbU; cbs[1] = cbP;
        var v = new Viewport { w = view.Width, h = view.Height, max = 1 };
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, IntPtr, void>)Fn(ctx, 33))(ctx, 1, &rtv, IntPtr.Zero);
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, Viewport*, void>)Fn(ctx, 44))(ctx, 1, &v);
        ((delegate* unmanaged[Stdcall]<IntPtr, int, void>)Fn(ctx, 24))(ctx, 4);
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, uint, void>)Fn(ctx, 11))(ctx, vs, IntPtr.Zero, 0);
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, uint, void>)Fn(ctx, 9))(ctx, ps, IntPtr.Zero, 0);
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)Fn(ctx, 16))(ctx, 0, 2, cbs);
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, void>)Fn(ctx, 13))(ctx, 3, 0);
        if (view.Width == t.w && view.Height == t.h)
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, void>)Fn(ctx, 47))(ctx, t.staging, t.tex);
        else
        {
            // ID3D11DeviceContext::CopySubresourceRegion. The rest of
            // the retained texture is neither read back nor displayed.
            var region = new Box { right = (uint)view.Width, bottom = (uint)view.Height, back = 1 };
            var copy = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, uint, IntPtr, uint, Box*, void>)Fn(ctx, 46);
            copy(ctx, t.staging, 0, 0, 0, 0, t.tex, 0, &region);
        }
        Mapped m;
        if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, int, uint, Mapped*, int>)Fn(ctx, 14))(ctx, t.staging, 0, 1, 0, &m) < 0) return false;
        try
        {
            int rowBytes = view.Width * 4, stride = to.w * 4;
            for (int y = 0; y < view.Height; y++)
                System.Buffer.MemoryCopy((byte*)m.data + y * m.row, (byte*)to.bits + y * stride, stride, rowBytes);
        }
        finally { ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)Fn(ctx, 15))(ctx, t.staging, 0); }
        return true;
    }
}
