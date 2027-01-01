using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

/// Logic uses scripted samples. Only the explicit screen test sends Windows input.
static class SelfTest
{
    static SelfTest()
    {
        // Model.Save must never overwrite the user's settings during an ordinary
        // test run. A caller can still supply its own isolated fixture directory.
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CATCURSOR_DIR")))
            Environment.SetEnvironmentVariable("CATCURSOR_DIR",
                Path.Combine(Path.GetTempPath(), "CatCursor.Tests", Guid.NewGuid().ToString("N")));
    }
    static readonly StringBuilder log = new StringBuilder(); static bool ok = true;
    static void Check(string n, bool b, object note = null) { log.AppendLine((b ? "PASS " : "FAIL ") + n + "  " + note); ok &= b; }
    static MouseSample At(double x, double y) => new MouseSample { p = new P2(x, y) };
    static HashSet<Act> Go(double secs, Follower f, Func<double, int, MouseSample> g) { var s = new HashSet<Act>(); for (int i = 0; i < (int)(secs * 60); i++) { f.step(1 / 60.0, g(i / 60.0, i)); s.Add(f.anim.act); } return s; }
    static Follower Fresh() { var f = new Follower { size = 0.72 }; f.jump(new P2(500, 500)); Go(1.5, f, (t, i) => At(500, 500)); return f; }
    static List<Act> Cues(double secs, Func<double, int, MouseSample> g) { var f = Fresh(); var l = new List<Act>(); for (int i = 0; i < (int)(secs * 60); i++) { f.step(1 / 60.0, g(i / 60.0, i)); if (f.cue is Act a) l.Add(a); } return l; }

    public static bool Logic(string path, bool render = false)
    {
        var f = Fresh(); Check("settles to idle", f.anim.act == Act.idle, f.anim.act);
        var paw = Rig.ProjectGround(M.cos(f.anim.heading) * 52, M.sin(f.anim.heading) * 52);
        Check("paws rest away from the pointer", M.hypot(f.pos.x + paw.x * 0.72 - 500, f.pos.y + (paw.y - 1) * .72 - 500) < 2);
        var rest = Rig.Build(f.anim.pose, Style.Builtins[0], f.anim.heading, f.anim.eyes, f.anim.time);
        double restGap = M.hypot(Rig.OriginX + (500 - f.pos.x) / .72f - rest.paw.x, Rig.OriginY + (500 - f.pos.y) / .72f - rest.paw.y);
        Check("resting paw keeps a useful gap", restGap > 15 && restGap < 45, restGap);
        foreach (var (n, x, y) in new[] { ("right", 900.0, 500.0), ("left", 100, 500), ("up", 500, 900), ("down", 500, 100) }) { f = Fresh(); var r = Go(0.6, f, (t, i) => At(x, y)); Check("runs " + n, r.Contains(Act.run)); Check("catches up " + n, M.hypot(f.pos.x - x, f.pos.y - y) < 45, f.gap); }
        foreach (var (n, a) in new[] { ("right", 0f), ("left", M.PI), ("up", M.PI / 2), ("down", -M.PI / 2) }) foreach (var v in new[] { 60.0, 150, 400 })
            { f = Fresh(); Go(1, f, (t, i) => At(500 + Math.Cos(a) * v * t, 500 + Math.Sin(a) * v * t)); Check($"faces {n} when going {n} at {v}", M.abs(M.wrapAngle(f.anim.heading - a)) < 0.3f, f.anim.heading); }
        f = Fresh(); float worst = 0; Go(20, f, (t, i) =>
        {
            var m = At(500 + 380 * Math.Sin(t * 3.1) * Math.Cos(t * 1.7), 500 + 300 * Math.Sin(t * 2.3)); m.leftClicks = i % 47 == 0 ? 1 : 0; m.scroll = i % 200 < 30 ? 6 : 0;
            var p = f.anim.pose; worst = new[] { worst, p.head.Length, p.hip.Length, p.chest.Length, p.fl.Length }.Max(); if (float.IsNaN(worst)) worst = 999; return m;
        }); Check("body holds together", worst < 95, worst);
        var random = new Random(422); bool sane = true; double largest = 0;
        for (int i = 0; i < 6000; i++)
        {
            double t = i / 60.0, dt = .001 + random.NextDouble() * .049;
            var m = At(500 + 460 * Math.Sin(t * 1.7) + 40 * Math.Sin(t * 8.1), 500 + 390 * Math.Cos(t * 1.3));
            m.left = i % 401 > 360; m.leftClicks = i % 137 == 0 ? 1 : 0; m.rightClicks = i % 181 == 0 ? 1 : 0;
            m.scroll = i % 83 < 12 ? (i % 166 < 83 ? 6 : -6) : 0; m.scrollMixed = i % 997 == 0; m.volume = i % 1601 == 0 ? .5f : (float?)null;
            f.step(dt, m);
            largest = Math.Max(largest, f.anim.pose.head.Length);
            if (double.IsNaN(f.pos.x) || double.IsNaN(f.pos.y) || double.IsInfinity(f.pos.x) || double.IsInfinity(f.pos.y) || float.IsNaN(f.anim.pose.head.Length) || f.anim.pose.head.Length > 160) sane = false;
        }
        Check("mixed mouse input stays stable", sane && largest < 160, largest);
        f = Fresh(); for (int i = 0; i < 40; i++) { var m = At(900, 500); m.leftClicks = 1; f.step(0.5, m); } Check("survives a slow computer", f.anim.pose.head.Length < 95);
        var monitor = new Native.RECT { l = 0, t = 0, r = 1920, b = 1080 };
        var full = new Native.RECT { l = 0, t = 0, r = 1920, b = 1080 };
        Check("desktop selection stays visible", Native.DesktopHost("Progman", 7, 7) && Native.DesktopHost("WorkerW", 7, 7));
        Check("other applications retain full-screen detection", !Native.DesktopHost("WorkerW", 8, 7) && !Native.DesktopHost("CabinetWClass", 7, 7));
        var shell = Native.GetShellWindow();
        if (shell != IntPtr.Zero)
            Check("shell stays visible with either notification state", !Native.Fullscreen(shell, false) && !Native.Fullscreen(shell, true));
        Check("borderless full-screen is detected", Native.CoversMonitor(full, monitor, unchecked((int)0x80000000)));
        Check("maximized window is not a game", !Native.CoversMonitor(full, monitor, 0x00C00000));
        Check("partly covering window is not a game", !Native.CoversMonitor(new Native.RECT { l = 0, t = 0, r = 1920, b = 1040 }, monitor, unchecked((int)0x80000000)));
        f = Fresh(); var home = f.pos; f.Enter(new P2(500, 500), 0, 1200);
        Check("entry starts on the original left side", f.Entering && f.pos.x < home.x - 90 && f.anim.act == Act.leap && f.cue == null);
        f.step(.22, At(500, 500));
        Check("entry follows a jump arc", f.Entering && f.anim.pose.lift > 1 && f.pos.x > 0 && f.pos.x < 500 && f.cue == null);
        while (f.Entering) f.step(1 / 60.0, At(500, 500));
        Check("entry lands near the pointer", !f.Entering && f.anim.pose.lift == 0 && M.hypot(f.pos.x - home.x, f.pos.y - home.y) < .05 && f.gap > 15);
        f.Enter(new P2(500, 500), 0, 1200); f.step(.1, At(500, 500)); f.CancelEntry();
        Check("hiding cancels the entry jump", !f.Entering && f.anim.pose.lift == 0);
        f = Fresh(); f.Enter(new P2(500, 500), 0, 1200); f.step(.1, At(500, 500));
        var clickDuringEntry = At(500, 500); clickDuringEntry.leftClicks = 1; f.step(1 / 60.0, clickDuringEntry);
        Check("click interrupts entry", !f.Entering && f.anim.act == Act.leftPaw && f.cue == Act.leftPaw);
        f = Fresh(); f.Enter(new P2(500, 500), 0, 1200); f.step(.1, At(500, 500));
        var volumeDuringEntry = At(500, 500); volumeDuringEntry.volume = .5f; f.step(1 / 60.0, volumeDuringEntry);
        Check("volume interrupts entry", !f.Entering && f.anim.act == Act.meow && f.cue == Act.meow);
        f = Fresh(); f.Enter(new P2(500, 500), 0, 1200); f.step(.1, At(500, 500));
        var wheelDuringEntry = At(500, 500); wheelDuringEntry.scroll = -6; f.step(1 / 60.0, wheelDuringEntry);
        Check("wheel interrupts entry with a push", !f.Entering && f.anim.act == Act.pushUp && f.cue == null);
        f = Fresh(); Go(.2, f, (t, i) => { var m = At(500, 500); m.leftClicks = i == 2 ? 1 : 0; return m; });
        bool hadContact = f.anim.pawContact.HasValue; f.Enter(new P2(500, 500), 0, 1200);
        Check("entry clears a stale paw target", hadContact && !f.anim.pawContact.HasValue);
        f = Fresh(); f.Enter(new P2(500, 500), 0, 1200); f.step(.22, At(700, 500));
        while (f.Entering) f.step(1 / 60.0, At(700, 500));
        Check("entry follows a moving pointer", f.pos.x > 600 && f.gap > 15);
        f = Fresh(); f.Enter(new P2(500, 500), 0, 1200);
        Go(.5, f, (t, i) => At(500, 500)); var lastSpot = f.pos;
        f.step(1.0 / 120, At(1100, 500));
        Check("late pointer changes do not teleport a landing", Math.Abs(f.pos.x - lastSpot.x) < 12);
        Go(.65, f, (t, i) => At(1100, 500));
        Check("pursuit takes over after landing", Math.Abs(f.pos.x - 1100) < 48 && !f.Entering);
        f = Fresh(); Check("slow move walks", Go(1, f, (t, i) => At(500 + 90 * t, 500)).Contains(Act.walk));
        MouseSample Still500(Action<int, Box> c, int i) { var b = new Box { m = At(500, 500) }; c(i, b); return b.m; }
        bool Does(double secs, Act a, Action<int, Box> c) { f = Fresh(); return Go(secs, f, (t, i) => Still500(c, i)).Contains(a); }
        Check("left click", Does(0.1, Act.leftPaw, (i, b) => b.m.leftClicks = i == 2 ? 1 : 0)); Check("right click", Does(0.1, Act.rightPaw, (i, b) => b.m.rightClicks = i == 2 ? 1 : 0)); Check("middle click", Does(0.1, Act.bothPaws, (i, b) => b.m.otherClicks = i == 2 ? 1 : 0));
        f = Fresh(); Go(0.2, f, (t, i) => { var m = At(500, 500); m.leftClicks = i == 2 ? 1 : 0; return m; });
        bool aligned = false; if (f.anim.pawContact is V2 cp) { var frame = Rig.Build(f.anim, Style.Builtins[0]); aligned = M.hypot(frame.paw.x - cp.x, frame.paw.y - cp.y) < .01f; }
        Check("paw lands exactly on the pointer", aligned);
        f = Fresh(); Check("drag", Go(0.5, f, (t, i) => { var m = At(500 + 100 * t, 500); m.left = true; m.leftClicks = i == 0 ? 1 : 0; return m; }).Contains(Act.drag));
        Go(1, f, (t, i) => At(550, 500)); Check("drag ends", f.anim.act == Act.idle, f.anim.act);
        Check("downward scrolling pushes the page up", Does(0.4, Act.pushUp, (i, b) => b.m.scroll = -6));
        f = Fresh(); var beforeTick = f.pos; var smallTick = Go(.35, f, (t, i) => { var m = At(500, 500); m.scroll = i == 0 ? -6 : 0; return m; });
        Check("one wheel tick pushes once in place", smallTick.Contains(Act.pushUp) && !smallTick.Contains(Act.run) && !smallTick.Contains(Act.roll) && M.hypot(f.pos.x - beforeTick.x, f.pos.y - beforeTick.y) < .01);
        Check("a single up tick does not flip", !Does(.9, Act.roll, (i, b) => b.m.scroll = i == 0 ? 6 : 0));
        Check("alternating wheel ticks do not flip", !Does(2, Act.roll, (i, b) => b.m.scroll = i % 4 == 0 ? (i % 8 == 0 ? 6 : -6) : 0));
        Check("mixed wheel frames do not flip", !Does(.8, Act.roll, (i, b) => { b.m.scroll = 6; b.m.scrollMixed = true; }));
        f = Fresh(); Go(0.6, f, (t, i) => { var m = At(560, 500); m.scroll = 4; return m; }); Check("the wheel does not hold it back", M.hypot(f.pos.x - 560, f.pos.y - 500) < 60, f.pos); Go(1, f, (t, i) => At(500, 500)); Check("swipes stop after the input", f.anim.act == Act.idle);
        CheckPawReach();
        CheckInputTransitions();
        CheckVolumeWatch();
        CheckVisibility();
        CheckTypingReturns();
        CheckMotion();
        CheckPageDeparture();
        CheckQuietMotion();
        CheckRelaxedContact();
        CheckHeadPass();
        CheckPagePress();
        CheckMonitorEdges();
        CheckFrameReuse();
        CheckLayerFrames();
        if (render) { CheckMenuRendering(); CheckEdgeRendering(); }
        CheckPetting();
        Check("volume talks", Does(0.1, Act.meow, (i, b) => b.m.volume = i == 1 ? 0.5f : (float?)null));
        CheckHeadEffects();
        f = Fresh(); var s = Go(1.6, f, (t, i) => At(500 + 35 * Math.Sin(t * 2 * Math.PI * 3), 500)); Check("gentle shake purrs", s.Contains(Act.purr) && !s.Contains(Act.fall));
        f = Fresh(); s = Go(1.6, f, (t, i) => At(500 + 150 * Math.Sin(t * 2 * Math.PI * 4), 500)); Check("hard shake falls", s.Contains(Act.fall) && !s.Contains(Act.purr));
        foreach (var (n, wide, fast, a) in new[] { ("spinning", 150.0, 4.0, Act.fall), ("purring", 35.0, 3.0, Act.purr) })
        {
            f = Fresh(); for (int i = 0; i < 200 && f.anim.act != a; i++) f.step(1 / 60.0, At(500 + wide * Math.Sin(i / 60.0 * 2 * Math.PI * fast), 500));
            int stalls = 0, busy = 0; double far = 0; for (int i = 0; i < 100; i++) { double q = i / 60.0 * 2.2; var p = f.pos; f.step(1 / 60.0, At(500 + 400 * Math.Sin(q), 900 - 400 * Math.Cos(q))); if (f.anim.act == a) busy++; if (i > 30) { far = Math.Max(far, f.gap); if (M.hypot(f.pos.x - p.x, f.pos.y - p.y) < 2) stalls++; } }
            // A broad sweep now ends a pet, while a dizzy fall keeps playing.
            bool correctDuration = a == Act.purr ? busy < 16 : busy == 100;
            Check("glides along while " + n, stalls == 0 && correctDuration && far < 260, $"{stalls} stalls, {busy} frames, {far:0} away");
        }
        f = Fresh(); s = Go(60, f, (t, i) => At(500, 500)); Check("sits, then sleeps", s.Contains(Act.sit) && f.anim.act == Act.sleep); Check("wakes", Go(0.3, f, (t, i) => At(530, 500)).Contains(Act.wake));
        f = Fresh(); f.allowSleep = false; Check("no nap when off", !Go(60, f, (t, i) => At(500, 500)).Contains(Act.sleep));
        Follower Left(Plaything toy) { var q = Fresh(); q.toy = toy; return q; }
        f = Left(Plaything.yarn); Check("does not play too soon", !Go(8, f, (t, i) => At(500, 500)).Contains(Act.play)); s = Go(40, f, (t, i) => At(500, 500));
        Check("plays when left alone, with breaks", s.Contains(Act.play) && s.Contains(Act.sit) && !s.Contains(Act.sleep)); Go(40, f, (t, i) => At(500, 500)); Check("sleeps after playing", f.anim.act == Act.sleep);
        f = Left(Plaything.fish); Check("plays nothing while you type", !Go(60, f, (t, i) => { var m = At(500, 500); m.typed = i % 60 == 0; return m; }).Contains(Act.play));
        foreach (var toy in Toys.Real)
        {
            f = Left(toy); Go(18, f, (t, i) => At(500, 500)); Check("plays with " + toy, f.anim.act == Act.play && f.anim.toy == toy && f.anim.toyShow > 0.95f);
            float jump = 0, body = 0; var old = toy.At(0).p; for (int i = 1; i < 3000; i++) { var here = toy.At(i / 120f).p; jump = Math.Max(jump, (here - old).Length); old = here; }
            var a = new Animator { toys = toy }; a.play(Act.play); for (int i = 0; i < 1500; i++) { a.step(1 / 60f); body = new[] { body, a.pose.head.Length, a.pose.fl.Length, a.pose.hl.Length }.Max(); }
            Check(toy + " moves smoothly", jump < 5 && body < 95, jump + " " + body);
            Go(0.1, f, (t, i) => At(560, 500)); Check("drops the " + toy + " when the mouse moves", f.anim.act != Act.play); Go(0.4, f, (t, i) => At(560, 500)); Check("and it is gone", f.anim.toyShow < 0.02f);
        }
        f = Left(Plaything.none); Check("no toy, no play", !Go(39, f, (t, i) => At(500, 500)).Contains(Act.play)); f = Left(Plaything.any); Go(18, f, (t, i) => At(500, 500)); Check("surprise picks a real toy", Toys.Real.Contains(f.anim.toy) && f.anim.act == Act.play);
        Check("one sound per click", Cues(1, (t, i) => Still500((n, b) => b.m.leftClicks = n == 2 ? 1 : 0, i)).SequenceEqual(new[] { Act.leftPaw })); Check("the wheel makes no sound", Cues(1, (t, i) => Still500((n, b) => b.m.scroll = 4, i)).Count == 0);
        Check("one sound per volume change", Cues(1, (t, i) => Still500((n, b) => b.m.volume = n == 1 ? 0.5f : (float?)null, i)).SequenceEqual(new[] { Act.meow }));
        Check("hard shake sounds once", Cues(1.6, (t, i) => At(500 + 150 * Math.Sin(t * 2 * Math.PI * 4), 500)).SequenceEqual(new[] { Act.fall })); Check("moving and resting are silent", Cues(60, (t, i) => At(500 + Math.Min(400, 300 * t), 500)).Count == 0);
        var broken = Sounds.Broken(); Check("every sound is there", broken.Length == 0, string.Join(" ", broken));
        CheckRestingDirection();
        var js = new System.Web.Script.Serialization.JavaScriptSerializer(); int lost = 0;
        for (int i = 0; i < 200; i++) { var r = Style.Surprise(); if (Style.FromJson(js.Deserialize<Dictionary<string, object>>(js.Serialize(r.ToJson()))).Key != r.Key) lost++; } Check("styles survive saving", lost == 0, lost);
        var mac = Style.FromJson(js.Deserialize<Dictionary<string, object>>("{\"id\":\"X\",\"name\":\"From a Mac\",\"animal\":\"fox\",\"pattern\":2,\"accessory\":\"bow\",\"fluff\":2.4000000953674316,\"nose\":true,\"emoji\":\"\U0001F438\"}")); Check("opens a style made on a Mac", mac.animal == Animal.fox && mac.pattern == Pattern.tuxedo && mac.accessory == Accessory.bow && mac.nose);
        var a1 = new Model(); a1.set.sounds = false; a1.set.soundVolume = 0.3;
        if (Style.CanEditStyles) { a1.Select("marmalade"); a1.Edit(x => x.fur = "3366FF"); a1.Edit(x => x.name = "Blue"); Check("editing a built-in makes one copy", a1.custom.Count == 1 && a1.Current.name == "Blue" && Style.Builtins[1].fur == "F08C2E"); }
        a1.Save(); var b1 = new Model(); Check("settings survive a restart", !b1.set.sounds && b1.set.soundVolume == 0.3);
        if (Style.CanEditStyles) { Check("styles survive a restart", b1.custom.Count == 1 && b1.Current.Key == a1.Current.Key); b1.Remove(b1.Current); Check("delete falls back to Midnight", b1.custom.Count == 0 && b1.Current.id == "midnight"); }
        b1.Save();
        var need = Enum.GetNames(typeof(Act)).Select(x => "move." + x).Concat(Enum.GetNames(typeof(Plaything)).Select(x => "toy." + x)).Concat(Enum.GetNames(typeof(Animal)).Select(x => "animal." + x)).Concat(Enum.GetNames(typeof(Pattern)).Select(x => "pattern." + x)).Concat(Enum.GetNames(typeof(Accessory)).Select(x => "wear." + x)).Concat(Style.Builtins.Select(x => "style." + x.id)).Where(k => Lang.L(k) == k).ToArray(); Check("every move and style has a Chinese text", need.Length == 0, string.Join(" ", need));
        Check("Simplified Chinese is fixed", Lang.L("menu.off") == "关闭猫猫" && Lang.L("cursor.login") == "登录时自动打开" && Style.Builtins[0].Title == "午夜");
        Check("a copy of a copy keeps its name", Model.CopyName("午夜") == "我的午夜" && Model.CopyName("我的午夜") == "我的午夜"); Check("fills in words", Lang.L("delete.ask", "name", "测试") == "确定删除“测试”？");
        File.WriteAllText(path, log.ToString()); return ok;
    }
    // Measure the final projected bones (including depth). The unmodified
    // animation pose cannot catch a runaway correction made in the rig.
    static double FrontSpan(RigFrame frame)
    {
        double longest = 0; int legs = 0;
        for (int i = 1; i < frame.prims.Count; i++)
        {
            var lower = frame.prims[i]; var upper = frame.prims[i - 1];
            if (lower.info.x != (float)Part.forelow || upper.info.x != (float)Part.foreleg) continue;
            var a = upper.a; var b = lower.b;
            longest = Math.Max(longest, new V3(a.x - b.x, a.y - b.y, a.z - b.z).Length);
            legs++;
        }
        return legs == 2 ? longest : double.NaN;
    }

    static void CheckRestingDirection()
    {
        for (int i = 0; i < 8; i++)
        {
            float angle = i * M.PI / 4;
            var f = Fresh();
            MouseSample Move(double d) => At(500 + d * M.cos(angle), 500 + d * .62 * M.sin(angle));
            MouseSample stop = Move(240);
            bool Aligned() => Math.Abs(M.wrapAngle(f.anim.bodyHeading - angle)) < .01 &&
                Math.Abs(f.anim.pose.headYaw) < .02;
            Go(1, f, (t, j) => Move(Math.Min(t * 400, 240)));
            Go(1.5, f, (t, j) => stop);
            bool standing = f.anim.act == Act.idle && Aligned();
            var anchor = f.pos;
            Go(6, f, (t, j) => stop);
            Check($"resting direction {i} survives standing and sitting",
                standing && f.anim.act == Act.sit && Aligned() &&
                M.hypot(f.pos.x - anchor.x, f.pos.y - anchor.y) < .1);

            var wheel = stop; wheel.scroll = -6;
            f.step(1.0 / 60, wheel);
            Go(2, f, (t, j) => stop);
            Check($"wheel settles in place facing the page from direction {i}",
                f.anim.act == Act.sit && Math.Abs(f.anim.bodyHeading - Animator.PageHeading) < .001 &&
                M.hypot(f.pos.x - anchor.x, f.pos.y - anchor.y) < .1 && f.anim.pose.tailSide < 0);
            f.RememberSpot(); f.Reappear(stop.p);
            Go(1, f, (t, j) => stop);
            Check($"fade preserves pursuit heading {i}", f.anim.act == Act.idle && Aligned());

            double turn = 0;
            f.Enter(stop.p, 0, 1000);
            for (int frame = 0; frame < 90; frame++)
            {
                float from = f.anim.heading;
                f.step(1.0 / 60, stop);
                turn += Math.Abs(M.wrapAngle(f.anim.heading - from));
            }
            bool landed = !f.Entering && Aligned();
            Go(43, f, (t, j) => stop);
            Check($"landing and sleeping preserve heading {i}",
                turn <= M.PI + .01 && landed && f.anim.act == Act.sleep && Aligned());
        }
    }

    static void CheckVolumeWatch()
    {
        // Complete samples explicitly. No audio device or timing sleeps.
        int requests = 0;
        TaskCompletionSource<float?> source = null;
        var audio = new VolumeWatch(() =>
        {
            requests++;
            source = new TaskCompletionSource<float?>();
            return source.Task;
        });
        float? Read(float? value)
        {
            audio.Step(true, false);
            source.SetResult(value);
            return audio.Step(false, false);
        }
        bool quiet = true;
        for (int i = 0; i < 500; i++) quiet &= !audio.Step(true, false).HasValue;
        Check("a stalled volume query never queues a second one", quiet && requests == 1);
        source.SetResult(.5f);
        Check("initial volume and small volume jitter are silent",
            !audio.Step(false, false).HasValue && !Read(.502f).HasValue);
        Check("a volume change is delivered exactly once",
            Read(0) == 0 && !audio.Step(false, false).HasValue && !Read(0).HasValue && Read(.45f) == .45f);
        Check("reconnecting an audio device starts a fresh baseline",
            !Read(null).HasValue && !Read(.8f).HasValue && Read(.9f) == .9f);
        audio.Step(true, false);
        int before = requests;
        audio.Step(true, true);
        audio.Step(true, false);
        source.SetResult(.1f);
        Check("a sample across full-screen suspension is discarded",
            !audio.Step(false, false).HasValue && before == requests && !Read(.7f).HasValue);
        before = requests;
        for (int i = 0; i < 10; i++) audio.Step(true, true);
        Check("no volume requests while suspended", requests == before);
        audio.Step(true, false);
        source.SetException(new InvalidOperationException("Test endpoint removed"));
        Check("a failed query cannot trigger a cue or disable later samples",
            !audio.Step(false, false).HasValue && !Read(.35f).HasValue && Read(.95f) == .95f);
        audio.Step(true, false);
        var stalled = source;
        before = requests;
        for (int i = 0; i < 10; ++i)
        {
            audio.Suspend();
            audio.Step(true, false);
        }
        stalled.SetResult(.1f);
        Check("overlay restarts share one stalled query and forget its value",
            requests == before && !audio.Step(false, false).HasValue &&
            !Read(.7f).HasValue && Read(.2f) == .2f);
    }

    static void CheckVisibility()
    {
        var f = Fresh();
        var v = new OverlayVisibility(true);
        var m = At(500, 500); m.typed = true;
        const double dt = .02;
        v.Step(dt, f, m, false, true, false);
        Check("typing hides a resting cat", v.Typing && v.Alpha < 1);
        v.Step(dt, f, m, false, false, false);
        Check("turning off hide while typing takes effect immediately", !v.Typing && !v.Enter);
        m.left = true;
        v.Step(dt, f, m, false, true, false);
        Check("a held button prevents a false typing hide", !v.Typing);
        m.left = false; m.volume = .5f;
        v.Step(dt, f, m, false, true, false);
        Check("volume feedback is visible after a media key", !v.Typing);
        m.volume = null; m.typed = false; m.scroll = 6;
        f.step(dt, m);
        int clears = 0;
        m.typed = true;
        for (int i = 0; i < 100; ++i)
        {
            bool visible = v.Alpha > 0;
            v.Step(dt, f, m, true, true, false);
            if (visible && v.Alpha == 0) clears++;
        }
        Check("full-screen suspension fades out once and cancels the swipe",
            v.Away && !v.Typing && !v.Enter && v.Alpha == 0 && clears == 1 && f.anim.act == Act.idle && !f.cue.HasValue);
        m.leftClicks = m.rightClicks = m.otherClicks = 1;
        m.volume = .8f; m.scrollMixed = true;
        v.DiscardPendingInput(ref m);
        Check("return discards hidden clicks, wheel, volume and keyboard activity",
            !m.direct && !m.scrollMixed && !m.typed && m.p.x == 500);
        var down = m; down.left = true;
        v.DiscardPendingInput(ref down);
        Check("a button still held on return stays held", down.left);
        m.typed = true;
        v.Step(dt, f, m, false, true, false);
        Check("leaving full screen by keyboard restores the cat", !v.Typing && v.Enter && v.Alpha == 1);
        f.Enter(m.p, 0, 1000);
        m.typed = false;
        v.Step(dt, f, m, false, true, false);
        Check("one reentry per hide", !v.Enter && f.Entering);
        m.typed = true;
        v.Step(dt, f, m, false, true, false);
        Check("typing during reentry cancels the leap", v.Typing && !f.Entering);
        v.Step(dt, f, m, false, true, true);
        Check("a mouse event cancels typing hide", !v.Typing);
    }

    static void CheckTypingReturns()
    {
        var f = Fresh();
        var v = new OverlayVisibility(true);
        var pointer = At(500, 500);
        void Frame(double dt, MouseSample m, bool moved = false)
        {
            v.Step(dt, f, m, false, true, false, moved);
            if (v.Enter) f.Enter(m.p, 0, 2000);
            f.step(dt, m);
        }
        void Wait(double seconds, bool typed = false)
        {
            var m = pointer; m.typed = typed;
            for (int i = 0; i < (int)(seconds * 50); i++) Frame(.02, m);
        }
        bool hides = true;
        void Hide()
        {
            Wait(1.2); Wait(.6, true);
            hides &= v.Typing && v.Alpha == 0;
        }

        var home = f.pos;
        Hide();
        pointer.p.x += 600;
        Frame(.001, pointer, true);
        bool smooth = v.Alpha > 0 && v.Alpha < .01 && !f.Entering;
        for (int i = 0; i < 250; i++)
        {
            double before = v.Alpha;
            Frame(.001, pointer);
            smooth &= v.Alpha >= before && v.Alpha - before < .007 && !v.Enter && !f.Entering;
        }
        Check("first typing return fades smoothly even at 1 ms intervals", smooth && v.Alpha == 1);
        Check("fade preserves the pointer offset with no side travel",
            M.hypot(f.pos.x - home.x - 600, f.pos.y - home.y) < .05 && f.anim.pose.lift == 0);

        Wait(.6, true); pointer.p.x += 12; Frame(.02, pointer, true); Wait(.08);
        double mid = v.Alpha;
        Wait(.04, true);
        double dim = v.Alpha;
        Frame(.02, pointer, true);
        Check("typing can reverse a partial fade without a jump",
            mid > dim && dim > 0 && v.Alpha > dim && v.Alpha < mid && !v.Enter);

        Hide(); Wait(45, true);
        var wheel = pointer; wheel.scroll = -6;
        Frame(.02, wheel, true);
        Check("a tick after a long typing session goes straight to the right paw",
            f.anim.act == Act.pushUp && !f.Entering && !v.Enter && v.Alpha < 1);
        Hide();
        var click = pointer; click.leftClicks = 1;
        Frame(.02, click, true);
        Check("clicks start immediately during the fade", f.cue == Act.leftPaw && !v.Enter && v.Alpha < 1);

        bool schedule = true;
        bool ignoredDrift = true;
        for (int i = 3; i <= 12; i++)
        {
            Hide();
            for (int j = 1; j <= 3; j++)
            {
                pointer.p.x += 1;
                Frame(.02, pointer, true);
                ignoredDrift &= v.Typing && v.ShowPointer && v.Alpha == 0 && !v.Enter;
            }
            pointer.p.x += 1;
            Frame(.02, pointer, true);
            schedule &= v.Enter == (i == 5) && f.Entering == (i == 5);
        }
        Check("tiny drift wakes the dot without consuming a return", ignoredDrift);
        Check("repeated typing fully fades out", hides);
        Check("only the fifth movement gets a leap during rapid typing switches", schedule);
        Wait(61, true);
        pointer.p.x += 12;
        Frame(.02, pointer, true);
        Check("an occasional typing leap is possible again after cooldown", v.Enter && f.Entering);
        Hide();
        f.Rescale(.5); v.Rescale(.5); pointer.p = pointer.p * .5;
        pointer.p.x += 2;
        Frame(.02, pointer, true);
        Check("a DPI change preserves the typing threshold and dot", v.Typing && v.ShowPointer && !v.Enter);
        pointer.p.y += 4;
        Frame(.02, pointer, true);
        Check("deliberate movement after a DPI change fades in", !v.Typing && !v.Enter && v.Alpha > 0);
    }

    static void CheckInputTransitions()
    {
        const double dt = 1.0 / 60;
        var press = At(500, 500); press.left = true; press.leftClicks = 1;
        var held = press; held.leftClicks = 0;
        var scroll = At(500, 500); scroll.scroll = -6;
        var f = Fresh();
        f.step(dt, press);
        f.step(dt, scroll);
        Check("one tick after release interrupts the tap", f.anim.act == Act.pushUp && f.cue == null);

        foreach (var act in new[] { Act.meow, Act.wake, Act.stretch, Act.purr })
        {
            f = Fresh(); f.anim.play(act);
            f.step(dt, scroll);
            Check("one tick interrupts " + act, f.anim.act == Act.pushUp && !f.anim.pawContact.HasValue);
        }

        f = Fresh(); f.step(dt, press);
        var other = held; other.right = true; other.rightClicks = 1;
        f.step(dt, other);
        Check("secondary press takes its own paw", f.anim.act == Act.rightPaw && f.cue == Act.rightPaw);
        f.step(dt, held);
        Check("releasing secondary restores primary without a new click",
            f.anim.act == Act.leftPaw && f.anim.held && !f.cue.HasValue);
        var volume = held; volume.volume = .3f;
        f.step(dt, volume);
        Check("volume cannot take over a held paw", f.anim.act == Act.leftPaw && !f.cue.HasValue);

        f = Fresh(); f.step(dt, press);
        var drag = held; drag.p.x += 20; drag.scroll = -6;
        f.step(dt, drag);
        Check("drag captures the wheel", f.anim.act == Act.drag && !f.cue.HasValue);
        var chord = drag; chord.right = true; chord.rightClicks = 1;
        f.step(dt, chord);
        Check("secondary press cannot break an active drag", f.anim.act == Act.drag && !f.cue.HasValue);
        f.step(dt, drag);
        // Raw input can coalesce a release and a new press into one frame.
        f.step(dt, press);
        f.step(dt, held);
        Check("re-press clears the old drag", f.anim.act == Act.leftPaw && !f.cue.HasValue);
        Check("blocked ticks are never replayed", !Go(1, f, (t, i) => At(500, 500)).Contains(Act.pushUp));

        f = Fresh(); f.step(dt, press);
        f.Rescale(1.5);
        var scaledHold = held; scaledHold.p *= 1.5;
        f.step(dt, scaledHold);
        Check("DPI change alone does not start a drag", f.anim.act == Act.leftPaw && !f.cue.HasValue);
        scaledHold.p.x += 30;
        f.step(dt, scaledHold);
        f.Rescale(1 / 1.5);
        f.step(dt, drag);
        Check("captured drag survives a DPI change", f.anim.act == Act.drag && !f.cue.HasValue);

        f = Fresh(); f.step(dt, press);
        Go(42, f, (t, i) => held);
        Check("a held button is active time", f.idle == 0 && f.calm == 0 && f.anim.held);
        Go(.8, f, (t, i) => At(500, 500));
        Check("release after a long hold does not start a nap", f.anim.act == Act.idle);

        foreach (bool click in new[] { false, true })
        {
            f = Fresh(); var anchor = f.pos;
            f.Enter(new P2(500, 500), 0, 1200);
            f.step(dt, click ? press : scroll);
            Check((click ? "press" : "wheel") + " that reveals the cat starts at its anchor",
                !f.Entering && f.anim.act == (click ? Act.leftPaw : Act.pushUp) &&
                M.hypot(f.pos.x - anchor.x, f.pos.y - anchor.y) < .05);
            f = Fresh(); f.Enter(new P2(500, 500), 0, 1200);
            for (int i = 0; i < 26; i++) f.step(dt, At(500, 500));
            var before = f.pos;
            var m = click ? press : scroll; m.p.x += 600;
            f.step(dt, m);
            double delta = M.hypot(f.pos.x - before.x, f.pos.y - before.y);
            Check("distant " + (click ? "press" : "tick") + " interrupts entry without teleport",
                !f.Entering && f.anim.act == (click ? Act.leftPaw : Act.pushUp) &&
                delta < 4200 * dt && !f.anim.pawContact.HasValue, delta);
        }

        foreach (bool dragMode in new[] { false, true })
        {
            double lo = double.MaxValue, hi = 0;
            foreach (int hz in new[] { 20, 24, 30, 60, 120, 240 })
            {
                f = Fresh(); var before = f.pos;
                var m = At(5500, 500); m.left = dragMode;
                if (dragMode) f.step(dt, press);
                for (int i = 0; i < hz; i++) f.step(1.0 / hz, m);
                double distance = f.pos.x - before.x;
                lo = Math.Min(lo, distance); hi = Math.Max(hi, distance);
            }
            Check((dragMode ? "drag" : "pursuit") + " speed stays consistent from 20 to 240 Hz",
                lo > (dragMode ? 3600 : 2800) && hi < lo * 1.02, $"{lo:F1} to {hi:F1}");
        }
    }

    static void CheckPawReach()
    {
        var style = Style.Builtins[0];
        foreach (int hz in new[] { 60, 120, 240 })
        {
            double dt = 1.0 / hz, longest = 0, error = 0;
            bool taps = true, moving = true;
            foreach (var button in new[] { Act.leftPaw, Act.rightPaw, Act.bothPaws })
            foreach (int side in new[] { -1, 1 })
            foreach (string path in new[] { "still", "menu", "move", "stop", "reverse", "flick", "double" })
            {
                bool stationary = path == "still" || path == "menu";
                var f = new Follower { size = path == "menu" ? .36 : .9 };
                f.jump(new P2(500 - side * 100, 500));
                double low = 100, high = -100;
                for (int i = -hz; i < hz / 2; i++)
                {
                    double t = i * dt;
                    double x = stationary ? Math.Min(0, t + .75) * 400 : 1600 * t;
                    if (t >= 0 && path == "stop") x = 0;
                    if (t >= 0 && path == "reverse") x = -x;
                    if (t > .15 && path == "flick") x = -950;
                    var m = At(500 + side * x, 500);
                    m.small = path == "menu";
                    bool press = i == 0 || (path == "double" && i == hz / 6);
                    if (press)
                    {
                        if (button == Act.leftPaw) m.leftClicks = 1;
                        else if (button == Act.rightPaw) m.rightClicks = 1;
                        else m.otherClicks = 1;
                    }
                    if (stationary && i >= 0)
                    {
                        m.left = button == Act.leftPaw; m.right = button == Act.rightPaw; m.other = button == Act.bothPaws;
                    }
                    f.step(dt, m);
                    if (i < 0) continue;
                    if (press) taps &= f.anim.act == button && f.cue == button;
                    var frame = Rig.Build(f.anim, style);
                    longest = Math.Max(longest, FrontSpan(frame));
                    if (path == "move" && t > .10 && t < .30)
                    {
                        low = Math.Min(low, f.anim.pose.hl.x); high = Math.Max(high, f.anim.pose.hl.x);
                        moving &= !f.anim.pawContact.HasValue;
                    }
                    if (stationary && t > .2)
                    {
                        double k = f.size * f.shrink;
                        error = Math.Max(error, M.hypot(frame.paw.x - Rig.OriginX - (m.p.x - f.pos.x) / k,
                                                       frame.paw.y - Rig.OriginY - (m.p.y - f.pos.y) / k));
                    }
                }
                if (path == "move") moving &= high - low > 8;
            }
            Check($"moving taps keep natural foreleg length at {hz} Hz", taps && longest < 46, longest);
            Check($"moving taps preserve the stride at {hz} Hz", moving);
            Check($"held taps stay on target at normal and menu sizes at {hz} Hz", error < .01, error);
        }
        var a = new Animator(); a.play(Act.leftPaw); a.seek(.18f);
        var normal = Rig.Build(a, style);
        a.pawContact = new V2(-3000, 1200);
        var far = Rig.Build(a, style);
        Check("unreachable targets leave the authored tap unchanged", M.hypot(far.paw.x - normal.paw.x, far.paw.y - normal.paw.y) < .001);
    }

    static void CheckHeadEffects()
    {
        var a = new Animator();
        bool correct = true;
        foreach (Act act in new[] { Act.idle, Act.sit, Act.fall, Act.idle })
        {
            a.play(act);
            for (int i = 0; i < 156; i++)
            {
                a.step(1f / 60);
                bool stars = act == Act.fall && a.t > .8f;
                correct &= Effects.Active(a) == stars;
            }
        }
        Check("stars appear after the tumble and clear on return to idle", correct);
        a.play(Act.leftPaw); a.seek(.18f);
        bool tap = Effects.Active(a);
        a.play(Act.sleep); a.seek(2);
        Check("tap marks and sleep cues still appear", tap && Effects.Active(a));
    }

    static void CheckPetting()
    {
        MouseSample Stroke(double t, int i) => At(500 + 35 * Math.Sin(t * 6 * Math.PI), 500);
        Check("five gentle reversals no longer trigger petting", !Go(.87, Fresh(), Stroke).Contains(Act.purr));
        Check("wide sweeps are not petting", !Go(2, Fresh(), (t, i) => At(500 + 71 * Math.Sin(t * 6 * Math.PI), 500)).Contains(Act.purr));
        Check("reversals across a page are not petting", !Go(2, Fresh(), (t, i) => At(Stroke(t, i).p.x, 500 + 200 * t)).Contains(Act.purr));
        var follow = Fresh();
        var reactions = new List<bool>();
        bool still = true;
        for (int frame = 0; frame < 28 * 60; frame++)
        {
            follow.step(1.0 / 60, Stroke(frame / 60.0, frame));
            if (follow.cue == Act.purr) reactions.Add(follow.anim.seatedPet);
            if (follow.anim.act != Act.purr) continue;
            var a = follow.anim;
            bool hearts = a.seatedPet && a.t > .22f && a.t < 1.40f;
            still &= a.spin == 0 && Effects.Active(a) == hearts;
        }
        Check("alternate nuzzle, seated pet, nuzzle", reactions.SequenceEqual(new[] { false, true, false }));
        Check("no petting spin and hearts only on the seated pose", still);
        double minimumEye = 1, maximumPitch = 0, maximumCurl = 0;
        var cat = new Animator();
        cat.play(Act.purr);
        for (int i = 0; i < 65; i++)
        {
            cat.step(1 / 60f);
            minimumEye = Math.Min(minimumEye, cat.pose.eyeOpen);
            maximumPitch = Math.Max(maximumPitch, cat.pose.headPitch);
            maximumCurl = Math.Max(maximumCurl, cat.pose.tailCurl);
        }
        Check("nuzzle squints, lifts chin slightly and curls tail", minimumEye < .4 && maximumPitch > .4 && maximumCurl > .25);
        cat.play(Act.idle); cat.play(Act.purr);
        cat.seek(.7f); var middle = cat.pose; cat.seek(1.4f);
        Check("seated pet tilts, half blinks and swishes tail", middle.hip.z < 25 && Math.Abs(middle.headRoll) > .18 && middle.eyeOpen > .2 && middle.eyeOpen < .45 && cat.pose.eyeOpen > .9 && Math.Abs(middle.tailSide - cat.pose.tailSide) > .4);
        foreach (int side in new[] { -1, 1 })
        {
            var f = Fresh();
            int i = 0;
            for (; i < 100 && f.anim.act != Act.purr; i++)
                f.step(1.0 / 60, At(500 + side * 35 * Math.Sin(i * Math.PI / 10), 500));
            float angle = f.anim.heading;
            for (int j = 0; j < 31; j++)
                f.step(1.0 / 60, At(500 + side * 35 * Math.Sin((i+j) * Math.PI / 10), 500));
            var head = f.anim.pose.head - Pose.Rest.head;
            var chest = f.anim.pose.chest - Pose.Rest.chest;
            float shift = head.x * M.cos(angle) - head.y * M.sin(angle);
            float chestShift = chest.x * M.cos(angle) - chest.y * M.sin(angle);
            Check("rubs towards the last stroke " + side, f.anim.act == Act.purr && shift * side > 4 && chestShift * side > .3);
            for (int j = 0; j < 48; j++) f.step(1.0 / 60, At(500 - side * 35, 500));
            Check("no delayed turn after petting " + side, M.cos(f.anim.heading) * M.cos(angle) > 0);
        }
        var cues = Cues(12, Stroke);
        Check("petting has its own 12 second cooldown", cues.Count(a => a == Act.purr) == 1);
        foreach (bool wheel in new[] { false, true })
        {
            var f = Fresh();
            var acts = Go(1.6, f, (t, i) =>
            {
                var m = Stroke(t, i);
                if (wheel) m.scroll = i % 4 == 0 ? -6 : 0;
                else { m.left = true; m.leftClicks = i == 0 ? 1 : 0; }
                return m;
            });
            Check(wheel ? "scrolling excludes petting" : "dragging excludes petting", !acts.Contains(Act.purr) && acts.Contains(wheel ? Act.pushUp : Act.drag));
            f = Fresh(); Go(1.4, f, Stroke);
            bool purring = f.anim.act == Act.purr;
            var action = At(500, 500);
            if (wheel) action.scroll = -6; else action.leftClicks = 1;
            f.step(1.0 / 60, action);
            Check(wheel ? "wheel replaces petting with a swipe" : "click interrupts petting", purring && f.anim.act == (wheel ? Act.pushUp : Act.leftPaw), f.anim.act);
        }
    }

    static void CheckPageDeparture()
    {
        foreach (int hz in new[] { 60, 120, 144, 240 })
        {
            double dt = 1.0 / hz;
            Follower Start(double wait)
            {
                var f = Fresh();
                f.size = .90;
                for (int i = 0; i < 2 * hz; i++)
                    f.step(dt, At(500, 500 + Math.Max(0, 150 - 450 * i * dt)));
                for (int i = 0; i < (int)Math.Round(wait * hz); i++)
                {
                    var m = At(500, 500);
                    if (i == 0) m.scroll = 6;
                    f.step(dt, m);
                }
                return f;
            }
            var cat = Start(1.3);
            bool smooth = cat.anim.act == Act.sit;
            for (int i = 1; i <= hz; i++)
            {
                float was = cat.anim.bodyHeading;
                cat.step(dt, At(500 + Math.Min(250, 600 * i * dt), 500));
                smooth &= Math.Abs(M.wrapAngle(cat.anim.bodyHeading - was)) <= 15 * dt + .003;
            }
            Check($"a down-to-right departure never flips at {hz} Hz",
                smooth && Math.Abs(cat.anim.bodyHeading) < .01);

            cat = Start(.2);
            bool chasing = false, seatedAgain = false;
            for (int i = 1; i <= hz; i++)
            {
                var m = At(500 + 600 * i * dt, 500);
                if (i % (hz / 10) == 0) m.scroll = -6;
                cat.step(dt, m);
                if (cat.anim.act == Act.walk || cat.anim.act == Act.run) chasing = true;
                if (i * dt > .075 && (!chasing || cat.anim.atPage)) seatedAgain = true;
            }
            Check($"a moving pointer interrupts a stroke without repeated sitting at {hz} Hz",
                chasing && !seatedAgain);
            Go(.5, cat, (t, i) => At(1100, 500));
            bool noReplay = !cat.anim.atPage;
            var next = At(1100, 500); next.scroll = -6;
            cat.step(dt, next);
            Check($"only a fresh tick resumes the paw after pursuit at {hz} Hz",
                noReplay && cat.anim.act == Act.pushUp);
        }
    }

    static void CheckQuietMotion()
    {
        var style = Style.Builtins[0];
        var f = new Follower { size = .9, allowSleep = false };
        f.jump(new P2(500, 680));
        Go(1.8, f, (t, i) => At(500, 500 + Math.Max(0, 180 - 450 * t)));
        var home = f.pos;
        float front = f.anim.bodyHeading;
        bool Planted() => M.hypot(f.pos.x - home.x, f.pos.y - home.y) < .01 &&
            Math.Abs(M.wrapAngle(f.anim.bodyHeading - front)) < .002;
        if (Style.OnlyBlackCat)
        {
            var frame = Rig.Build(f.anim, style);
            Check("a frontal tail clears the ears", f.anim.pose.tailUp < -.75f &&
                frame.prims.Where(q => q.info.x == (int)Part.tail).Max(q => q.b.y + q.b.w) < frame.head.y + 14);
        }
        Go(.25, f, (t, i) => At(505, 500));
        Check("the eyes look right without moving the feet", Planted() && Rig.Build(f.anim, style).u.gaze.x > .08f);
        Go(.25, f, (t, i) => At(495, 500));
        Check("glancing reverses without a body turn", Planted() && Rig.Build(f.anim, style).u.gaze.x < -.08f);
        Go(.86, f, (t, i) => At(500, 500));
        var flick = f.anim.pose;
        var ears = Rig.Build(f.anim, style).prims.Where(q => q.info.x == (int)Part.ear && q.info.z == 1).ToArray();
        flick.earFlick = 0;
        var still = Rig.Build(flick, style, front, f.anim.eyes, f.anim.time)
            .prims.Where(q => q.info.x == (int)Part.ear && q.info.z == 1).ToArray();
        Check("an ear flick leaves the other ear still", Planted() &&
            ears.Zip(still, (x, y) => M.hypot(x.b.x - y.b.x, x.b.y - y.b.y)).Count(d => d > .1) == 1);
        Go(6.3, f, (t, i) => At(500, 500));
        Go(.25, f, (t, i) => At(500, 505));
        Check("a seated glance does not stand up", Planted() && f.anim.act == Act.sit && f.anim.pose.gazeY > .5);
        bool tracking = true, watched = false, leftRange = false;
        for (int i = 1; i <= 240; i++)
        {
            f.step(1d / 60, At(500 + .25 * i, 505));
            bool looking = f.anim.glance.x != 0;
            watched |= looking;
            if (watched && !looking) leftRange = true;
            tracking &= f.idle == 0 && !(leftRange && looking) && (i <= 64 || leftRange);
        }
        // The standing point moves to the left of a rightward-bound pointer.
        Check("slow travel escapes the glance radius just once", watched && leftRange && tracking && Math.Abs(f.anim.heading) < .05 &&
            Math.Abs(f.pos.x + 52 * f.size - 560) < 3);

        foreach (int hz in new[] { 60, 120, 144, 240 })
        {
            f = new Follower { size = .9, allowSleep = false };
            f.jump(new P2(500, 500));
            double dt = 1d / hz;
            for (int i = 1; i <= hz; i++) f.step(dt, At(500 + 900 * i * dt, 500));
            bool ran = f.anim.act == Act.run, braced = false, quiet = true;
            for (int i = 0; i < hz; i++)
            {
                f.step(dt, At(1400, 500));
                braced |= f.anim.brake > .7f && f.anim.pose.fl.z < 7 && f.anim.pose.fr.z < 7;
                quiet &= !f.cue.HasValue && f.anim.act != Act.sit;
            }
            Check($"braking plants the paws and releases at {hz} Hz", ran && braced && quiet &&
                f.anim.brake == 0 && f.anim.act == Act.idle && f.anim.pose.tailUp > .7f);
        }
        var tick = At(1400, 500); tick.scroll = 6;
        f.step(1d / 60, tick);
        var reading = Go(54.9, f, (t, i) => At(1400, 500));
        Check("reading stays quiet with naps off", f.anim.atPage && f.anim.act == Act.sit &&
            f.anim.drowsy == 0 && !reading.Contains(Act.stretch) && !reading.Contains(Act.sleep));
        var later = Go(59, f, (t, i) => At(1400, 500));
        Check("a reading stretch returns to the same seated view", f.anim.atPage && f.anim.act == Act.sit &&
            later.Contains(Act.stretch) && !later.Contains(Act.sleep));

        f.allowSleep = true;
        f.step(1d / 60, tick);
        Go(37.2, f, (t, i) => At(1400, 500));
        bool blink = f.anim.pose.eyeOpen < .28 && f.anim.drowsy > 0;
        Go(.9, f, (t, i) => At(1400, 500));
        bool awake = f.anim.act == Act.sit && f.anim.pose.eyeOpen > .8;
        Go(1.85, f, (t, i) => At(1400, 500));
        float pitch = f.anim.pose.headPitch;
        Check("a slow blink and a nod precede sleep", blink && awake && f.anim.pose.head.z < 58 &&
            f.anim.pose.eyeOpen < .1 && f.anim.act == Act.sit);
        Go(.35, f, (t, i) => At(1400, 500));
        Check("the head stays low when the nap begins", f.anim.atPage && f.anim.act == Act.sleep &&
            Math.Abs(f.anim.pose.headPitch - pitch) < .04);
        Go(1, f, (t, i) => At(1400, 500));
        Check("the sleeping cat settles into a loaf", f.anim.act == Act.sleep && f.anim.pose.chest.z < 16);
        f = Fresh();
        Go(36, f, (t, i) => At(500, 500));
        bool nodding = f.anim.drowsy > 0;
        var tap = At(500, 500); tap.leftClicks = 1;
        f.step(1d / 60, tap);
        Check("a click interrupts the nod immediately", nodding && f.anim.drowsy == 0 && f.cue == Act.leftPaw);
    }

    // Compare in pointer coordinates, independent of the rig's target.
    static double TipDistance(Follower f, RigFrame frame, P2 pointer)
    {
        double k = f.size * f.shrink;
        return M.hypot(f.pos.x + (frame.paw.x - Rig.OriginX) * k - pointer.x,
                       f.pos.y + (frame.paw.y - Rig.OriginY) * k - pointer.y);
    }

    static Follower SettledCat(int hz, bool page, int direction = 0)
    {
        double dt = 1d / hz, angle = direction * Math.PI / 4;
        MouseSample Approach(double d) => At(500 + d * Math.Cos(angle), 500 + .62 * d * Math.Sin(angle));
        var f = new Follower { size = .9, allowSleep = false };
        f.jump(Approach(-180).p);
        for (int i = 0; i < 2 * hz; i++)
            f.step(dt, Approach(Math.Min(0, -180 + i * dt * 500)));
        if (page)
        {
            var tick = At(500, 500); tick.scroll = 6;
            f.step(dt, tick);
            for (int i = 0; i < 1.3 * hz; i++) f.step(dt, At(500, 500));
        }
        return f;
    }

    static void CheckRelaxedContact()
    {
        var style = Style.Builtins[0];
        var frame = new RigFrame();
        foreach (int hz in new[] { 60, 120, 144, 240 })
        {
            double dt = 1d / hz;
            Follower Start(bool page) => SettledCat(hz, page);

            foreach (bool page in new[] { false, true })
            {
                var cat = Start(page);
                var home = cat.pos; float heading = cat.anim.bodyHeading;
                float pitch = cat.anim.pose.headPitch;
                bool planted = true, aligned = true;
                for (int i = 0; i < hz; i++)
                {
                    cat.step(dt, At(i < hz / 3 ? 492 : 472, 500));
                    planted &= M.hypot(cat.pos.x - home.x, cat.pos.y - home.y) < .01 &&
                        Math.Abs(M.wrapAngle(cat.anim.bodyHeading - heading)) < .002 &&
                        (!page || (cat.anim.atPage && cat.anim.act == Act.sit));
                }
                Check($"a small return leaves feet planted (page={page}) at {hz} Hz", planted);
                if (!page) Check($"looks down at a nearby pointer at {hz} Hz",
                    cat.anim.pose.headPitch < pitch - .08 && cat.anim.pose.gazeY < -.2);
                foreach (var key in new[] { Act.leftPaw, Act.rightPaw, Act.bothPaws })
                {
                    cat = Start(page);
                    for (int i = 0; i < hz / 5; i++) cat.step(dt, At(472, 500));
                    var m = At(472, 500);
                    m.left = key == Act.leftPaw; m.right = key == Act.rightPaw; m.other = key == Act.bothPaws;
                    for (int i = 0; i < hz / 2; i++)
                    {
                        cat.step(dt, m);
                        Rig.BuildInto(frame, cat.anim, style);
                        aligned &= cat.anim.act == key && FrontSpan(frame) < 47 &&
                            ((i + 1) * dt < .15 || TipDistance(cat, frame, m.p) < .01);
                    }
                }
                Check($"all held buttons recover the resting offset (page={page}) at {hz} Hz", aligned);
            }

            // The follower can still be decelerating when the mouse makes
            // a correction. Continue the same trace past the turn threshold.
            var braking = Start(false);
            for (int i = 1; i <= hz / 2; i++) braking.step(dt, At(500 + i * dt * 500, 500));
            for (int i = 0; i < hz / 10; i++) braking.step(dt, At(750, 500));
            for (int i = 1; i <= hz / 3; i++) braking.step(dt, At(750 - Math.Min(28, i * dt * 210), 500));
            bool sameSide = Math.Abs(braking.anim.bodyHeading) < .01;
            for (int i = 1; i <= hz; i++) braking.step(dt, At(722 - Math.Min(70, i * dt * 210), 500));
            Check($"braking resists a short correction but follows a reversal at {hz} Hz",
                sameSide && Math.Abs(M.wrapAngle(braking.anim.bodyHeading - M.PI)) < .01);

            var drag = Start(false);
            var held = At(500, 500); held.left = true;
            bool grip = true;
            for (int i = 0; i < hz; i++)
            {
                held.p.x = 500 - Math.Min(30, Math.Max(0, i * dt - .25) * 75);
                drag.step(dt, held);
                if (i * dt < .18) continue;
                Rig.BuildInto(frame, drag.anim, style);
                grip &= TipDistance(drag, frame, held.p) < .01 && FrontSpan(frame) < 47 &&
                    Math.Abs(drag.anim.bodyHeading) < .01;
            }
            Check($"the second paw joins without losing the dot at {hz} Hz", grip && drag.anim.act == Act.drag);
            Check($"the back feet settle during a held drag at {hz} Hz",
                (drag.anim.pose.hl - Pose.Rest.hl).Length < .01 && (drag.anim.pose.hr - Pose.Rest.hr).Length < .01);
            held.left = false;
            drag.step(dt, held);
            Rig.BuildInto(frame, drag.anim, style);
            Check($"release begins at the visible paws at {hz} Hz",
                !drag.anim.pawContact.HasValue && TipDistance(drag, frame, held.p) < 4);

            drag = Start(false); held.left = true;
            for (int i = 0; i < hz; ++i)
            {
                held.p.x = 500 - i * dt * 950;
                drag.step(dt, held);
            }
            Check($"a sustained fast drag turns and gives chase at {hz} Hz", drag.anim.act == Act.drag &&
                Math.Abs(M.wrapAngle(drag.anim.bodyHeading - M.PI)) < .02 && drag.pos.x < -300 &&
                drag.anim.dragStride > .9f);
        }
    }

    static void CheckPagePress()
    {
        var frame = new RigFrame();
        foreach (int hz in new[] { 60, 144 })
        {
            double turn = 0, step = 0, error = 0;
            bool landed = true;
            for (int dir = 0; dir < 8; dir++)
            foreach (var key in new[] { Act.leftPaw, Act.rightPaw, Act.bothPaws })
            {
                var f = SettledCat(hz, true, dir);
                var home = f.pos;
                float heading = f.anim.bodyHeading;
                var m = At(500, 500);
                m.left = key == Act.leftPaw; m.right = key == Act.rightPaw; m.other = key == Act.bothPaws;
                for (int i = 0; i < hz; i++)
                {
                    if (i == hz / 3) m = At(500, 500);
                    f.step(1d / hz, m);
                    turn = Math.Max(turn, Math.Abs(M.wrapAngle(f.anim.bodyHeading - heading)));
                    step = Math.Max(step, M.hypot(f.pos.x - home.x, f.pos.y - home.y) / f.size);
                    Rig.BuildInto(frame, f.anim, Style.Builtins[0]);
                    landed &= FrontSpan(frame) < 47;
                    if (i >= .16 * hz && i < hz / 3)
                    {
                        landed &= f.anim.act == key;
                        error = Math.Max(error, TipDistance(f, frame, m.p));
                    }
                }
            }
            Check($"a page press avoids a half turn at {hz} Hz", turn <= .401 * Math.PI, turn);
            Check($"a page press takes only a short step at {hz} Hz", step < 27, step);
            Check($"all three page presses reach the dot at {hz} Hz", landed && error < .01, error);
        }
    }

    static Follower AtCorner(int hx, int hy, int dir, bool page, int hz = 120)
    {
        var f = SettledCat(hz, page, dir);
        f.screen = new ScreenArea(hx < 0 ? 500 : -500, hy < 0 ? 500 : -500,
                                  hx > 0 ? 500 : 1500, hy > 0 ? 500 : 1500);
        for (int i = 0; i < hz; i++) f.step(1d / hz, At(500, 500));
        return f;
    }

    static void CheckMonitorEdges()
    {
        // A monitor to the left, 300 physical pixels higher than its neighbour.
        var bounds = new Native.RECT { l = -1920, t = -300, r = 0, b = 780 };
        ScreenArea Area(int y) => MonitorArea.Limits(bounds, new Native.POINT { x = -1, y = y },
            1.5, 1, (px, py) => px == 0 && py >= 0);
        var corner = Area(-300).Fit(new P2(50, 200), 1);
        Check("negative monitor origin and scaled top/right inset",
            Math.Abs(corner.x + 22 + 1d / 1.5) < .001 && Math.Abs(corner.y - 122) < .001);
        Check("an adjoining display leaves the seam open", Area(100).Fit(new P2(50, 0), 1).x == 50);

        var frame = new RigFrame();
        foreach (int hz in new[] { 60, 240 })
        {
            double worst = 0, span = 0, stride = 0;
            bool held = true;
            foreach (int hx in new[] { -1, 1 })
            foreach (int hy in new[] { -1, 1 })
            foreach (bool page in new[] { false, true })
            {
                var f = AtCorner(hx, hy, hx < 0 ? 7 : 5, page, hz);
                for (int i = 0; i < 2 * hz; i++)
                {
                    double travel = 100 * Math.Max(0, .8 - Math.Abs(1d - (double)i / hz));
                    var m = At(500 - hx * travel, 500 - hy * travel);
                    m.left = true; m.leftClicks = i == 0 ? 1 : 0;
                    var from = f.pos;
                    f.step(1d / hz, m);
                    Rig.BuildInto(frame, f.anim, Style.Builtins[0]);
                    span = Math.Max(span, FrontSpan(frame));
                    if (i >= .16 * hz)
                    {
                        held &= f.anim.tapping || f.anim.act == Act.drag;
                        worst = Math.Max(worst, TipDistance(f, frame, m.p));
                        stride = Math.Max(stride, hz * M.hypot(f.pos.x - from.x, f.pos.y - from.y));
                    }
                }
                held &= f.anim.act == Act.drag;
            }
            Check($"corner drags stay planted at {hz} Hz", held && worst < .01, worst);
            Check($"corner presses keep natural arm lengths at {hz} Hz", span < 47, span);
            Check($"slow drags cross the inset smoothly at {hz} Hz", stride < 170, stride);
        }
    }

    // Count body pixels after clipping against the two physical edges.
    // Transparent padding and the soft shadow do not count toward coverage.
    static unsafe void CheckEdgeRendering()
    {
        double least = 1;
        using (var s = new Surface((int)Rig.CanvasW, (int)Rig.CanvasH))
        foreach (int hx in new[] { -1, 1 })
        foreach (int hy in new[] { -1, 1 })
        for (int dir = 0; dir < 8; dir++)
        {
            var f = AtCorner(hx, hy, dir, false);
            Still.Live(s, f.anim, Style.Builtins[0], 1);
            Native.GdiFlush();
            int visible = 0, total = 0;
            var pixels = (byte*)s.bits;
            double ox = (f.pos.x - 500) / f.size - Rig.OriginX;
            double oy = (f.pos.y - 500) / f.size - Rig.OriginY;
            for (int y = 0; y < s.h; y++)
            for (int x = 0; x < s.w; x++)
            {
                if (pixels[4 * (y * s.w + x) + 3] < 128) continue;
                total++;
                if ((ox + x) * hx <= 0 && (oy + s.h - y) * hy <= 0) visible++;
            }
            least = Math.Min(least, (double)visible / Math.Max(1, total));
        }
        Check("most of the resting cat remains visible in all four corners", least > .64, least);
    }

    static void CheckHeadPass()
    {
        var frame = new RigFrame();
        var style = Style.Builtins[0];
        foreach (int hz in new[] { 60, 120, 144, 240 })
        {
            double dt = 1d / hz;
            foreach (bool page in new[] { false, true })
            {
                bool planted = true, aligned = true, looking = true;
                for (int dir = 0; dir < 8; dir++)
                {
                    var f = SettledCat(hz, page, dir);
                    var home = f.pos; float heading = f.anim.bodyHeading;
                    // Aim at the rendered face, independent of the hit test.
                    Rig.BuildInto(frame, f.anim, style);
                    double x = home.x + (frame.head.x - Rig.OriginX) * f.size;
                    double y = home.y + (frame.head.y - Rig.OriginY) * f.size;
                    double low = 500 - 18 * f.size;
                    int steps = (int)Math.Round(.22 * hz);
                    void Move(MouseSample m)
                    {
                        f.step(dt, m);
                        planted &= M.hypot(f.pos.x - home.x, f.pos.y - home.y) < .05 &&
                            Math.Abs(M.wrapAngle(f.anim.bodyHeading - heading)) < .002 &&
                            (!page || (f.anim.atPage && f.anim.act == Act.sit));
                    }
                    for (int i = 1; i <= steps; i++)
                        Move(At(500 + (x - 500) * i / steps, 500 + (y - 500) * i / steps));
                    // One pass straddles the idle-to-sit transition.
                    for (int i = 0; i < (dir == 4 ? 7 : .08) * hz; i++) Move(At(x, y));
                    for (int i = 1; i <= steps; i++) Move(At(x, y + (low - y) * i / steps));
                    looking &= f.anim.lookDown > .5f;
                    for (int i = 0; i < hz / 3; i++) Move(At(x, low));

                    var press = At(x, low); press.left = true;
                    for (int i = 1; i <= hz / 3; i++)
                    {
                        f.step(dt, press);
                        Rig.BuildInto(frame, f.anim, style);
                        aligned &= f.anim.act == Act.leftPaw && FrontSpan(frame) < 47 &&
                            Math.Abs(M.wrapAngle(f.anim.bodyHeading - heading)) < .01 &&
                            (i * dt < .15 || TipDistance(f, frame, press.p) < .01);
                    }
                }
                Check($"face to toes stays planted (page={page}) at {hz} Hz", planted);
                if (!page) Check($"follows the pointer with the chin at {hz} Hz", looking);
                Check($"click after face pass lands without a pivot (page={page}) at {hz} Hz", aligned);
            }

            var chase = SettledCat(hz, false, 2);
            double side = 0;
            for (int i = 1; i <= hz; i++)
            {
                chase.step(dt, At(500, 500 - Math.Min(190, i * dt * 760)));
                side = Math.Max(side, Math.Abs(chase.pos.x - 500));
            }
            Check($"straight vertical pursuit turns without orbiting at {hz} Hz",
                side < 1 && Math.Abs(chase.anim.bodyHeading + M.PI / 2) < .01 && chase.gap < 25, side);
        }
    }

    static void CheckFrameReuse()
    {
        var style = Style.Builtins[0];
        var a = new Animator();
        a.play(Act.leftPaw); a.seek(.16f);
        var snapshot = Rig.Build(a, style);
        var frame = new RigFrame(); var other = new RigFrame();
        Rig.BuildInto(frame, a, style);
        var paw = frame.paw;
        Check("live projection skips debug bones", frame.bones.Count == 0 && snapshot.bones.Count == 8 &&
            frame.prims.Count == snapshot.prims.Count && paw.x == snapshot.paw.x);
        a.play(Act.sit); a.seek(.9f); a.heading = 0;
        Rig.BuildInto(other, a, style, true);
        var otherPaw = other.paw;
        Check("live surfaces own independent frame data", other.bones.Count == 8 && otherPaw.x != paw.x &&
            frame.paw.x == paw.x && frame.bones.Count == 0);
        Rig.BuildInto(other, a, style);
        Check("reusing a frame clears debug data and preserves snapshots", other.bones.Count == 0 &&
            other.paw.x == otherPaw.x && other.prims.Count == Rig.Build(a, style).prims.Count &&
            snapshot.paw.x == paw.x && snapshot.bones.Count == 8);

        Surface surface = null;
        try
        {
            Surface.Resize(ref surface, 64, 64);
            var old = surface; var scratch = old.LiveFrame;
            bool reused = !Surface.Resize(ref surface, 64, 64) && old == surface;
            bool failed = false;
            try { Surface.Resize(ref surface, 64, 0); }
            catch (ArgumentOutOfRangeException) { failed = true; }
            surface.Clear();
            Check("a failed resize keeps the old bitmap usable", reused && failed && surface == old);
            bool resized = Surface.Resize(ref surface, 64, 48);
            Check("a height-only resize transfers frame storage", resized && surface != old &&
                surface.h == 48 && surface.LiveFrame == scratch);
            old.Dispose();
            bool closed = false;
            try { old.Clear(); }
            catch (ObjectDisposedException) { closed = true; }
            Check("a retired canvas cannot write to released memory", closed);

            var backing = new Size(64, 48);
            var view = new Size(41, 31);
            var same = surface;
            bool cropped = !Surface.Resize(ref surface, backing, view) &&
                surface.View == view && surface.bmp.Size == backing && surface.LiveFrame == scratch;
            Check("menu resizing reuses the surface with its original pitch", cropped && surface == same);
            bool rejected = false;
            try { Surface.Resize(ref surface, backing, new Size(65, 31)); }
            catch (ArgumentOutOfRangeException) { rejected = true; }
            Check("a rejected viewport leaves the visible rectangle intact",
                rejected && surface == same && surface.View == view);
            Check("returning to full size restores the view without an allocation",
                !Surface.Resize(ref surface, 64, 48) && surface.View == backing && surface == same);
        }
        finally { surface?.Dispose(); }
    }

    static void CheckLayerFrames()
    {
        Check("resting frames stay valid until a full second without updates",
            !OverlayWindows.Expired(0, 999) && OverlayWindows.Expired(0, 1000));
        Check("frame timeout survives a tick count rollover",
            !OverlayWindows.Expired(int.MaxValue - 15, int.MinValue + 16) &&
            OverlayWindows.Expired(int.MaxValue - 15, int.MinValue + 1000));

        Surface canvas = null;
        try
        {
            Surface.Resize(ref canvas, new Size(48, 40), new Size(30, 24));
            canvas.Clear();
            Check("transparent margins are not an opaque black frame", !Layer.SolidBlack(canvas));
            using (var g = Graphics.FromImage(canvas.bmp))
                g.FillRectangle(Brushes.Black, new Rectangle(Point.Empty, canvas.View));
            Check("detect pure black inside the cropped view despite transparent padding", Layer.SolidBlack(canvas));
            canvas.bmp.SetPixel(29, 23, Color.FromArgb(255, 1, 1, 1));
            Check("keep a dark frame with detail in the final pixel", !Layer.SolidBlack(canvas));
        }
        finally { canvas?.Dispose(); }
    }

    // Opt-in native test. Keep the HWND outside the entire virtual desktop.
    // No global input, system pointer changes, screen capture or power changes.
    public static bool LayerTest(string path)
    {
        Watch(path, 20);
        using (var windows = new OverlayWindows())
        {
            var desktop = System.Windows.Forms.SystemInformation.VirtualScreen;
            var frame = new OverlayWindows.Frame { left = desktop.Left - 500, top = desktop.Top - 500, dt = 1.0 / 60 };
            void Show(double alpha, int age = 0)
            {
                frame.started = unchecked(Environment.TickCount - age);
                frame.alpha = alpha;
                windows.Show(frame);
            }
            Check("no window shown before a frame arrives", !windows.CatVisible);
            var canvas = windows.CatCanvas(1.3555, 1.3555);
            void Draw() { canvas.Clear(); canvas.bmp.SetPixel(5, 5, Color.White); }
            Draw(); Show(1);
            Check("a fresh upload shows the layer", windows.CatVisible);
            bool steady = true;
            for (int i = 0; i < 24; i++)
            {
                Thread.Sleep(55);
                steady &= windows.CatVisible;
                Show(1);
            }
            Check("normal idle refresh keeps a resting cat visible", steady && windows.CatVisible);
            Show(0);
            Check("complete fade hides the native window", !windows.CatVisible);
            Show(1); Show(.001);
            Check("alpha rounded down to zero hides the window", !windows.CatVisible);
            Show(1);
            using (var g = Graphics.FromImage(canvas.bmp)) g.Clear(Color.Black);
            Show(1);
            Check("a solid black frame withdraws the layer", !windows.CatVisible);
            Draw(); Show(1);
            Check("good frame restores the window", windows.CatVisible);
            Check("window hides independently when frame delivery stalls",
                SpinWait.SpinUntil(() => { Thread.Sleep(15); return !windows.CatVisible; }, 3500));
            Show(1, 2000);
            Check("a late frame cannot revive the stale window", !windows.CatVisible);
            Show(1);
            Check("fresh frame after a stall restores the window", windows.CatVisible);
        }
        File.WriteAllText(path, log.ToString());
        return ok;
    }

    // Optional off-screen test. The default logic run does not require
    // creating a Direct3D device or compiling shaders.
    static unsafe void CheckMenuRendering()
    {
        var style = Style.Builtins[0];
        var cat = new Animator();
        Surface canvas = null;
        int allocated = 0, frames = 0, blackFrames = 0;
        string mismatch = null;
        var actions = (Act[])Enum.GetValues(typeof(Act));
        try
        {
            foreach (double scale in new[] { .36, .9, 1.8 })
            {
                var backing = Layer.CatSize(scale);
                foreach (var act in actions)
                {
                    cat.play(act);
                    foreach (double factor in new[] { .62, .81, 1.0 })
                    {
                        var view = Layer.CatSize(scale * factor);
                        if (Surface.Resize(ref canvas, backing, view)) allocated++;
                        cat.heading = M.wrapAngle(frames * .41f);
                        cat.seek(factor == .62 ? .18f : factor == .81 ? .48f : 1.52f);
                        void Draw(Surface dst) => Still.Live(dst, cat, style, (float)(scale * factor), .13f, -.27f);
                        using (var exact = new Surface(view.Width, view.Height))
                        {
                            Draw(canvas); Draw(exact);
                            Native.GdiFlush();
                            if (Layer.SolidBlack(canvas)) blackFrames++;
                            for (int y = 0; y < view.Height && mismatch == null; y++)
                            {
                                uint* a = (uint*)canvas.bits + y * canvas.w;
                                uint* b = (uint*)exact.bits + y * exact.w;
                                for (int x = 0; x < view.Width; x++)
                                    if (a[x] != b[x]) { mismatch = $"{act} {view} at ({x},{y})"; break; }
                            }
                        }
                        frames++;
                    }
                }
            }
        }
        finally { canvas?.Dispose(); }
        Check("the menu reuses one backing bitmap per display size", allocated == 3, allocated);
        Check("no normal cat frame is rejected as solid black", blackFrames == 0 && frames > 0, frames);
        Check("menu shrink and restore match an exact-size bitmap", mismatch == null, mismatch ?? $"{frames} frames");
    }

    // Replay the same physical gestures at common desktop refresh rates.
    static void CheckMotion()
    {
        MouseSample Wheel(double dy) { var m = At(500, 500); m.scroll = dy; return m; }
        foreach (int hz in new[] { 60, 120, 240 })
        {
            double dt = 1.0 / hz;
            var f = Fresh();
            foreach (int dir in new[] { -1, 1 })
            {
                f = Fresh();
                if (dir > 0) Go(2, f, (t, i) => At(Math.Min(500, 330 + t * 420), 500));
                var home = f.pos; float angle = f.anim.heading;
                var expected = dir < 0 ? Act.pushUp : Act.pushDown;
                bool onePaw = true, steady = true, backLeft = true, turnedFirst = true, away = true;
                double early = 0, late = 0, raised = 0, longest = 0;
                double pivot = Animator.PageTurnTime(angle);
                for (int i = 0; i < 8 * hz; i++)
                {
                    f.step(dt, Wheel(i % (hz / 10) == 0 ? 6 * dir : 0));
                    var a = f.anim; var p = a.pose;
                    steady &= a.act == expected && a.spin == 0 && Math.Abs(p.rollY) < .01 &&
                        a.pawContact == null && f.cue == null;
                    double sinceTurn = (i + 1) * dt - pivot;
                    if (sinceTurn < -.005) turnedFirst &= p.fr.z < 12;
                    if (sinceTurn > .015) backLeft &= Math.Abs(a.bodyHeading - Animator.PageHeading) < .01;
                    onePaw &= Math.Abs(p.fl.z - 5) < .1 && p.grip <= .001;
                    if (p.fr.z > 48) raised += dt;
                    if (i == (int)((pivot + .16) * hz) || i == (int)((pivot + .36) * hz))
                    {
                        // Project the actual wrist and toes, including elbow flexion.
                        var frame = Rig.Build(a, Style.Builtins[0]);
                        // In camera space, +y is up and negative z points into the screen.
                        away &= frame.u.headF.x < -.35f && frame.u.headF.y > .10f && frame.u.headF.z < -.4f &&
                            !frame.prims.Any(q => q.info.x == (float)Part.paw && q.info.w > .01f);
                        var rightTip = frame.bones[1][3];
                        onePaw &= p.grip < -.9f && rightTip.x > Rig.OriginX + 14;
                        double tip = rightTip.y;
                        if (sinceTurn < .25) early = tip; else late = tip;
                        longest = Math.Max(longest, FrontSpan(frame));
                    }
                }
                Check($"long scroll {dir} without roll or running at {hz} Hz", steady);
                Check($"right paw lifts beside the cheek at {hz} Hz, {dir}", onePaw && raised > .7 && longest < 43, $"{raised:F2}s, leg {longest:F2}");
                Check($"turns back-left before lifting at {hz} Hz, {dir}", backLeft && turnedFirst);
                Check($"head and paw face into the screen toward upper left at {hz} Hz, {dir}", away);
                Check($"first stroke follows page direction at {hz} Hz, {dir}", dir * (early - late) > 24, $"{early:F1} to {late:F1}");
                Check($"pivot keeps the pointer anchor at {hz} Hz, {dir}", Math.Abs(angle - f.anim.heading) < .01 &&
                    M.hypot(home.x - f.pos.x, home.y - f.pos.y) < .05);
                // Check every frame: a brief stand or turn can be gone by the last sample.
                bool seated = true;
                float seatHeight = f.anim.pose.hip.z;
                void StaySeated(MouseSample m, Act stroke)
                {
                    f.step(dt, m);
                    seated &= (f.anim.act == stroke || f.anim.act == Act.sit) &&
                        Math.Abs(f.anim.bodyHeading - Animator.PageHeading) < .001 &&
                        f.anim.pose.tailSide < 0 && Math.Abs(f.anim.pose.hip.z - seatHeight) < .1;
                }
                for (int i = 0; i < 2 * hz; ++i) StaySeated(Wheel(0), expected);
                Check($"lowers the paw without turning or standing at {hz} Hz, {dir}",
                    seated && f.anim.act == Act.sit && Math.Abs(f.anim.pose.grip) < .01 &&
                    Math.Abs(f.anim.pose.fr.z - 5) < .05 && M.hypot(home.x - f.pos.x, home.y - f.pos.y) < .05);
                for (int i = 0; i < hz; ++i) StaySeated(At(500 + 2 * Math.Sin(i * dt * 23), 500), Act.sit);
                var opposite = dir > 0 ? Act.pushUp : Act.pushDown;
                StaySeated(Wheel(-6 * dir), opposite);
                bool reversed = f.anim.act == opposite;
                for (int i = 0; i < hz * 7; ++i) StaySeated(Wheel(0), opposite);
                Check($"jitter and a later reverse tick keep the seated view at {hz} Hz, {dir}",
                    seated && reversed && f.anim.act == Act.sit);
                for (int i = 0; i < hz; ++i) f.step(dt, At(500 + dir * 120 * (i + 1) * dt, 500));
                Check($"real movement leaves the page at {hz} Hz, {dir}",
                    f.anim.act == Act.walk && dir * M.cos(f.anim.bodyHeading) > .99 && f.gap < 55);

                f = Fresh();
                if (dir > 0) Go(2, f, (t, i) => At(Math.Min(500, 330 + t * 420), 500));
                home = f.pos; angle = f.anim.heading; f.RememberSpot();
                Go(.55, f, (t, i) => At(500 - dir * 300 * t, 500)); // unseen movement must not pick the side
                f.Enter(new P2(500, 500), 0, 1000);
                var start = f.pos;
                bool smooth = true; double peakHeight = 0;
                for (int i = 0; i < hz && f.Entering; i++)
                {
                    var prev = f.pos; f.step(dt, At(500, 500));
                    peakHeight = Math.Max(peakHeight, f.anim.pose.lift);
                    if ((prev.x - f.pos.x) * dir < -.01 || Math.Abs(prev.x - f.pos.x) > 460 * dt ||
                        f.anim.pawContact.HasValue || f.cue.HasValue) smooth = false;
                }
                Check($"leap travels from facing side {dir} at {hz} Hz", (start.x - home.x) * dir > 130 * f.size &&
                    peakHeight > 32 && smooth, $"{start.x:F2} to {f.pos.x:F2}, {peakHeight:F1} high");
                Check($"returns to original spot {dir} at {hz} Hz", !f.Entering && f.anim.pose.lift == 0 &&
                    Math.Abs(f.anim.heading - angle) < .001 && M.hypot(f.pos.x - home.x, f.pos.y - home.y) < .1);
            }

            f = Fresh(); double first = 0, peak = 0;
            for (int i = 0; i < hz / 2; i++)
            {
                var prev = f.pos;
                f.step(dt, At(1300, 500));
                double step = M.hypot(f.pos.x - prev.x, f.pos.y - prev.y);
                if (i == 0) first = step;
                peak = Math.Max(peak, step);
            }
            Check($"smooth launch and fast catch-up at {hz} Hz", first < .5 * peak && peak < 3400 * dt && f.gap < 40, $"{first:F2}, {peak:F2}, {f.gap:F2}");
        }
        foreach (float start in new[] { -M.PI, -2.35f, -M.PI / 2, -.8f, 0, .9f, M.PI / 2, 2.25f })
        {
            var a = new Animator { heading = start };
            a.play(Act.pushUp);
            for (int i = 0; i < 42; i++) a.step(1 / 120f);
            bool turned = Math.Abs(a.bodyHeading - Animator.PageHeading) < .001;
            a.play(Act.pushDown); a.step(1 / 120f);
            var frame = Rig.Build(a, Style.Builtins[0]);
            Check($"wheel direction change holds back-left view from {start:F2}", turned &&
                Math.Abs(a.bodyHeading - Animator.PageHeading) < .001 &&
                frame.u.headF.x < -.35f && frame.u.headF.y > .10f && frame.u.headF.z < -.4f);
        }
        var q = Fresh();
        var mixed = Go(9, q, (t, i) => Wheel(i % 4 == 0 ? (i % 8 == 0 ? 6 : -6) : 0));
        Check("quick wheel reversals never start a flip", !mixed.Contains(Act.roll) && !mixed.Contains(Act.run));
        q = Fresh(); Go(.55, q, (t, i) => Wheel(.3));
        Check("precise wheel pushes gently", q.anim.act == Act.pushDown);
        Go(.3, q, (t, i) => Wheel(-.3));
        Check("swipe reverses without turning around", q.anim.act == Act.pushUp &&
            Math.Abs(q.anim.bodyHeading - Animator.PageHeading) < .01);
        Check("wheel reversal keeps the left paw planted", Math.Abs(q.anim.pose.fl.z - 5) < .1 && q.anim.pose.grip < -.9);
        var dragPose = new Animator(); dragPose.play(Act.drag); dragPose.seek(.18f);
        Check("file drag keeps both paws", (dragPose.pose.fl - new V3(32, 5, 7)).Length < .01 &&
            (dragPose.pose.fr - new V3(32, -5, 7)).Length < .01 && dragPose.pose.grip == 0);
        var hit = At(500, 500); hit.leftClicks = 1; q.step(1.0 / 60, hit);
        Check("click interrupts a swipe", q.anim.act == Act.leftPaw);
        q = Fresh(); Go(2, q, (t, i) => At(Math.Min(500, 330 + t * 420), 500));
        Go(.55, q, (t, i) => Wheel(i % 6 == 0 ? 6 : 0));
        q.step(1.0 / 60, hit); Go(.18, q, (t, i) => At(500, 500));
        var tap = Rig.Build(q.anim, Style.Builtins[0]);
        Check("click after a right-to-left pivot returns to the pointer", q.anim.pawContact is V2 target &&
            M.hypot(tap.paw.x - target.x, tap.paw.y - target.y) < .01 && Math.Abs(q.anim.bodyHeading - q.anim.heading) < .01);
        q = Fresh(); Go(2, q, (t, i) => Wheel(i == 0 ? -6 : 0));
        bool quiet = true;
        for (int i = 0; i < 60; i++)
        {
            q.step(1.0 / 60, Wheel(0));
            quiet &= q.anim.act == Act.sit && !Effects.Active(q.anim) &&
                Math.Abs(q.anim.bodyHeading - Animator.PageHeading) < .001;
        }
        Check("the page seat stays quiet until the next input", quiet);
        q.step(1.0 / 60, hit); Go(.18, q, (t, i) => Wheel(0));
        tap = Rig.Build(q.anim, Style.Builtins[0]);
        Check("a click from the page seat reaches the pointer", q.anim.act == Act.leftPaw &&
            q.anim.pawContact is V2 aim && M.hypot(tap.paw.x - aim.x, tap.paw.y - aim.y) < .01);
        q = Fresh(); Go(43, q, (t, i) => Wheel(i == 0 ? 6 : 0));
        Check("sitting after scrolling still allows a nap", q.anim.act == Act.sleep &&
            Math.Abs(q.anim.bodyHeading - Animator.PageHeading) < .001);
        q = Fresh(); q.Enter(new P2(12, 500), 0, 1000);
        Check("entry switches sides safely near an edge", q.pos.x > 110 && q.pos.x < 250);
        q = Fresh();
        var reading = Go(48, q, (t, i) => Wheel(i % 5 == 0 ? -6 : 0));
        Check("reading a long page keeps swiping", reading.SetEquals(new[] { Act.pushUp }));
        q = Fresh(); Go(45, q, (t, i) => Wheel(0));
        Check("wheel lets a sleeping cat sleep", Go(1.5, q, (t, i) => Wheel(6)).SetEquals(new[] { Act.sleep }));
    }

    sealed class Box { public MouseSample m; }

    static void Shot(string path) { var b = System.Windows.Forms.Screen.PrimaryScreen.Bounds; using (var i = new Bitmap(b.Width, b.Height)) { using (var g = Graphics.FromImage(i)) g.CopyFromScreen(b.X, b.Y, 0, 0, b.Size); i.Save(path, ImageFormat.Png); } }

    /// Puts the real overlay on the real screen, first with a scripted pointer, then with simulated mouse input.
    public static bool Screen(string dir)
    {
        var area = System.Windows.Forms.Screen.PrimaryScreen.Bounds; double cx = area.Width / 2.0, cy = -area.Height / 2.0; var seen = new HashSet<Act>(); int n = 0, frames = 0; double next = 0; var end = new ManualResetEvent(false);
        var model = new Model(); model.set.sounds = false; model.Select("marmalade");
        var o = new Overlay(model) { done = () => end.Set() };
        o.script = t =>
        {
            var m = At(cx, cy);
            if (t < 1.5) m.p = new P2(cx + 300 * Math.Cos(t * 3), cy + 160 * Math.Sin(t * 3));
            else if (t < 3) m.leftClicks = t > 2.2 && !seen.Contains(Act.leftPaw) ? 1 : 0;
            else if (t < 4) m.scroll = 5;
            else if (t < 5.5) m.volume = t > 4.4 && !seen.Contains(Act.meow) ? 0.8f : (float?)null;
            else if (t < 7) m.p = new P2(cx + 160 * Math.Sin(t * 25), cy);
            else if (t > 10) return null;
            return m;
        };
        o.watch = (t, s, f) =>
        {
            frames++; seen.Add(f.anim.act);
            if (t <= next) return;
            next = t + .5;
            using (var snapshot = s.bmp.Clone(new Rectangle(Point.Empty, s.View), s.bmp.PixelFormat))
                snapshot.Save(Path.Combine(dir, $"frame{++n:00}.png"), ImageFormat.Png);
        };
        var w = System.Diagnostics.Stopwatch.StartNew(); o.Start(); Thread.Sleep(4800); Shot(Path.Combine(dir, "screen.png")); end.WaitOne(20000); double secs = w.Elapsed.TotalSeconds; o.Stop();
        Check("the cat runs on screen", o.failed == null && frames > 50, $"{frames} frames in {secs:0.0} s, software drawing: {Renderer.Shared.Software} {o.failed}");
        foreach (var a in new[] { Act.run, Act.pushDown, Act.leftPaw, Act.meow, Act.fall }) Check("shows " + a, seen.Contains(a));

        // Real input, sent through Windows itself
        long arrow = SystemPointer.Fingerprint(); seen.Clear(); o = new Overlay(model); o.watch = (t, s, f) => { lock (seen) seen.Add(f.anim.act); };
        o.Start(); Thread.Sleep(1500); long dot = SystemPointer.Fingerprint(); Check("the arrow turns into a dot", dot != arrow);
        void Send(int x, int y, int data, int flags) => Native.SendInput(1, new[] { new Native.MOUSEINPUT { dx = x, dy = y, data = data, flags = flags } }, System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.MOUSEINPUT)));
        void Move(double x, double y) => Send((int)(x * 65535), (int)(y * 65535), 0, 0x8001);
        bool Saw(Act a) { lock (seen) return seen.Contains(a); }
        for (int i = 0; i < 40; i++) { Move(0.3 + i * 0.01, 0.5); Thread.Sleep(15); } Thread.Sleep(900); Native.GetCursorPos(out var at); Check("simulated mouse moves the pointer", Math.Abs(at.x - 0.69 * area.Width) < 5, at.x); Check("follows the real pointer", Saw(Act.run) || Saw(Act.walk)); double S = Native.Scale(at);
        Check("stands at the real pointer", M.hypot(o.follower.pos.x - at.x / S, o.follower.pos.y + at.y / S) < 45, $"{o.follower.pos.x:0},{o.follower.pos.y:0} pointer {at.x},{at.y}"); Shot(Path.Combine(dir, "live.png"));
        Send(0, 0, 0, 0x8); Send(0, 0, 0, 0x10); Thread.Sleep(600); Check("hears a right click", Saw(Act.rightPaw));
        lock (seen) seen.Clear(); for (int i = 0; i < 6; i++) { Send(0, 0, -120, 0x800); Thread.Sleep(60); } Thread.Sleep(300); Check("hears scrolling", Saw(Act.pushUp) && !Saw(Act.roll));
        o.ToggleYarn(); Thread.Sleep(500); Check("throws the yarn", o.HasYarn && o.failed == null); Shot(Path.Combine(dir, "yarn.png")); o.ToggleYarn(); Thread.Sleep(300); Check("puts the yarn away", !o.HasYarn);
        model.set.hidePointer = false; Thread.Sleep(500); Check("shows the arrow when asked", SystemPointer.Fingerprint() == arrow); model.set.hidePointer = true; Thread.Sleep(500);
        // Typing hides everything, but clicks in an administrator program must not be mistaken for typing.
        void Key() { foreach (int up in new[] { 0, 2 }) Native.SendInput(1, new[] { new Native.MOUSEINPUT { type = (IntPtr)1, dx = 0x10, dy = up } }, System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.MOUSEINPUT))); }
        bool Soon(Func<bool> f) => SpinWait.SpinUntil(() => { Thread.Sleep(30); return f(); }, 3000);
        Check("asks Windows what it may hear", Reach.Now() == Hearing.all, Reach.Now());
        Key(); Check("typing hides the dot", Soon(() => SystemPointer.Fingerprint() != dot && SystemPointer.Fingerprint() != arrow));
        o.hearing = () => Hearing.administrator; Check("the dot is back in an administrator program", Soon(() => SystemPointer.Fingerprint() == dot));
        Key(); Thread.Sleep(700); Check("and stays there", SystemPointer.Fingerprint() == dot);
        o.hearing = () => Hearing.elsewhere; Check("the permission screen gets the normal arrow", Soon(() => SystemPointer.Fingerprint() == arrow));
        o.hearing = () => Hearing.all; Check("and the dot returns after it", Soon(() => SystemPointer.Fingerprint() == dot));
        o.Stop(); Check("gives the arrow back", SystemPointer.Fingerprint() == arrow); Check("no errors", o.failed == null, o.failed);
        File.WriteAllText(Path.Combine(dir, "screen.txt"), log.ToString()); return ok;
    }

    /// If a test gets stuck, writes down what every step was doing instead of just timing out.
    static string step = "start";
    static void Watch(string file, int seconds)
    {
        var main = Thread.CurrentThread;
        new Thread(() =>
        {
            Thread.Sleep(seconds * 1000);
#pragma warning disable 618
            string where; try { main.Suspend(); where = new System.Diagnostics.StackTrace(main, false).ToString(); } catch (Exception e) { where = e.Message; } finally { try { main.Resume(); } catch (ThreadStateException) { } }
#pragma warning restore 618
            File.WriteAllText(file, log + "FAIL stuck at " + step + "\n" + where); Environment.Exit(4);
        }) { IsBackground = true }.Start();
    }

    public static bool StudioTest(string dir)
    {
        Directory.CreateDirectory(dir);
        if (!Style.CanEditStyles) return BlackCatStudioTest(dir);
        Watch(Path.Combine(dir, "studio.txt"), 240);
        var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown }; var model = new Model(); model.set.sounds = false; model.Select("tuxedo");
        var s = new Studio(model); s.Show(); Exception bad = null; app.DispatcherUnhandledException += (o, e) => { bad = e.Exception; e.Handled = true; };
        void Wait(double secs) { var f = new DispatcherFrame(); var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(secs) }; t.Tick += (o, e) => { t.Stop(); f.Continue = false; }; t.Start(); Dispatcher.PushFrame(f); }
        Wait(1.5); s.Snap(Path.Combine(dir, "studio-style.png")); Shot(Path.Combine(dir, "studio-screen.png")); int steps = 0;
        foreach (var now in s.ClickEverything()) { step = now; Wait(0.06); steps++; if (now == "cursor tab") { Wait(0.4); s.Snap(Path.Combine(dir, "studio-cursor.png")); } if (now == "style Emoji") { Wait(0.4); s.Snap(Path.Combine(dir, "studio-emoji.png")); } if (bad != null) { Check(now, false, bad); break; } }
        Check("every button works", bad == null, steps + " presses");
        var characters = new[] { "bear", "fox", "marmalade", "santa", "midnight", "smoke" };
        foreach (var look in new[] { "yarn", "parts" })
        {
            s.Dress(look); for (int i = 0; i < 6; i++) { model.Select(characters[i]); s.OpenTab(i); Wait(0.2); s.Snap(Path.Combine(dir, look + "-" + i + ".png")); }
        }
        Check("switches designs while open", bad == null && model.custom.Count == 0, bad);
        step = "own styles"; model.Select("fox"); model.Edit(x => x.fur = "3366FF"); model.Add(Style.Surprise()); Wait(0.6); s.Snap(Path.Combine(dir, "studio-own.png"));
        foreach (bool red in new[] { true, false }) { Model.Red = red; Still.AppIcon(Style.Builtins[1], 256).Save(Path.Combine(dir, red ? "icon-yarn.png" : "icon-parts.png")); }
        step = "every setting"; int pressed = 0; foreach (var look in new[] { "parts", "yarn" }) { s.Dress(look); for (int i = 0; i < 6; i++) { pressed += s.ClickForm(i); Wait(0.05); } } Check("every setting moves", pressed > 100 && bad == null, pressed + " " + bad); Check("the design is remembered", model.set.look == "yarn"); s.Snap(Path.Combine(dir, "studio-after.png")); Check("own styles appear", model.custom.Count == 2 && bad == null, bad);
        step = "closing"; s.Close(); Wait(0.2); Check("closes", bad == null, bad); File.WriteAllText(Path.Combine(dir, "studio.txt"), log.ToString()); return ok;
    }

    static bool BlackCatStudioTest(string dir)
    {
        Watch(Path.Combine(dir, "studio.txt"), 60);
        var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
        var model = new Model(); model.set.sounds = false;
        var s = new Studio(model) { Left = -10000, Top = -10000, ShowInTaskbar = false, ShowActivated = false };
        Exception bad = null; app.DispatcherUnhandledException += (o, e) => { bad = e.Exception; e.Handled = true; };
        void Wait(double secs) { var f = new DispatcherFrame(); var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(secs) }; t.Tick += (o, e) => { t.Stop(); f.Continue = false; }; t.Start(); Dispatcher.PushFrame(f); }
        s.Show(); Wait(0.8); s.Snap(Path.Combine(dir, "studio-chinese.png"));
        Check("Chinese settings render", bad == null, bad);
        Check("language picker is removed", Studio.Count((System.Windows.FrameworkElement)s.Content, "language") == 0);
        int pressed = s.ClickForm(5); Wait(0.2); Check("cursor settings still work", pressed > 0 && bad == null, pressed);
        s.Close(); Wait(0.1); File.WriteAllText(Path.Combine(dir, "studio.txt"), log.ToString()); return ok;
    }
}
