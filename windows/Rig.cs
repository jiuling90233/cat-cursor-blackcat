using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using static M;

[StructLayout(LayoutKind.Sequential)]
struct Prim             // one rounded bone, already projected to the screen
{
    public V4 a, b;     // x, y, depth, radius
    public V4 sh;       // shadow end points on the ground
    public V4 up;       // view-space back direction and blend softness, or whisker control offset
    public V4 info;     // part, t0, t1, ear side or exposed paw pad. For whiskers: part, strength, side, unused
}
[StructLayout(LayoutKind.Sequential)]
struct Uniforms
{
    public V4 view, headC, headF, headL, headU, fur, fur2, eye, pupil, outline, line, inner, acc;
    public V4 p1;       // pattern, outline width, eye mode, eye open
    public V4 p2;       // mouth, spinner (-1 = none), nose, eye size
    public V4 p3;       // shadow alpha, pupil size, animal, black-cat rendering
    public V4 gaze;     // offset in the face's left/up axes, measured in eye radii
    public V4 bounds;   // conservative pixel rectangle for the black cat
}
enum Part { body = 0, neck, head, foreleg, forelow, hindleg, hindlow, paw, ear, tail, acc, white, muzzle, whisker }

sealed class RigFrame
{
    // Match C1 in cat.hlsl. Each live drawing surface owns one frame.
    public const int MaxPrimitives = 100;
    public readonly List<Prim> prims = new List<Prim>(80);
    public Uniforms u;
    public V2 head, earTop, paw;
    public readonly List<V2[]> bones = new List<V2[]>();

    public void Reset()
    {
        prims.Clear(); bones.Clear();
        u = default; head = earTop = paw = default;
    }
}

/// Canvas: 240 x 220 units, ground point of the cat at (120, 58), y up.
struct Rig
{
    public const float CanvasW = 240, CanvasH = 220, OriginX = 120, OriginY = 58;
    const float camS = 0.42f, camC = 0.9075f;       // camera looks down about 25 degrees
    public static V2 ProjectGround(float x, float y) => new V2(x, y * camS);

    readonly RigFrame o;
    readonly bool includeBones;
    Pose pose; readonly float ch, sh, cx, sx, cy, sy; readonly bool rolling; readonly float pawBlend;
    V3 F, L, U; float hs;

    Rig(RigFrame output, bool includeBones, Pose p, float heading, Act? action = null, float dragBlend = .5f)
    {
        this = default;
        o = output;
        this.includeBones = includeBones;
        pose = Style.OnlyBlackCat ? Shape(p) : p; ch = cos(heading); sh = sin(heading); cx = cos(p.rollX); sx = sin(p.rollX); cy = cos(p.rollY); sy = sin(p.rollY);
        rolling = abs(p.rollX) > 0.01f || abs(p.rollY) > 0.01f;
        // The input selects the tapping paw. Never switch feet just because
        // one moves past the other while the cat is changing direction.
        pawBlend = action == Act.leftPaw ? 0 : action == Act.rightPaw ? 1 :
                   action == Act.drag ? dragBlend :
                   action == Act.bothPaws ? .5f : clamp01((pose.fr.x - pose.fl.x) / 12 + .5f);
    }
    /// Real-cat proportions for the black cat: a longer body and longer legs, with every act keeping its own shape.
    static Pose Shape(Pose p)
    {
        const float ground = 5, kx = 1.25f, kz = 1.2f;
        float cx = (p.hip.x + p.chest.x) * 0.5f, dh = (p.hip.x - cx) * (kx - 1f), dc = (p.chest.x - cx) * (kx - 1f);
        p.hip.x += dh; p.hl.x += dh; p.hr.x += dh; p.tailBase.x *= kx;
        p.chest.x += dc; p.fl.x += dc; p.fr.x += dc; p.head.x += dc;
        p.hip.z = ground + (p.hip.z - ground) * kz; p.chest.z = ground + (p.chest.z - ground) * kz; p.head.z = ground + (p.head.z - ground) * kz; p.tailBase.z *= kz;
        return p;
    }
    static readonly float legK = Style.OnlyBlackCat ? 0.89f : 1f, earK = Style.OnlyBlackCat ? 0.95f : 1f, tailK = Style.OnlyBlackCat ? 0.9f : 1f;
    V3 Rot(V3 v) { if (!rolling) return v; var a = new V3(v.x * cy + v.z * sy, v.y, -v.x * sy + v.z * cy); return new V3(a.x, a.y * cx - a.z * sx, a.y * sx + a.z * cx); }
    V3 World(V3 q)
    {
        const float pivot = 23;
        q.z -= pivot; q = Rot(q); q.z += pivot;
        q.x *= 1 - pose.squash * 0.5f; q.y *= 1 - pose.squash * 0.5f; q.z = q.z * (1 + pose.squash) + pose.lift;
        return new V3(q.x * ch - q.y * sh, q.x * sh + q.y * ch, q.z);
    }
    V3 ViewDir(V3 d) { var q = Rot(d); var w = new V3(q.x * ch - q.y * sh, q.x * sh + q.y * ch, q.z); return new V3(w.x, w.y * camS + w.z * camC, -w.y * camC + w.z * camS); }
    static V3 Proj(V3 w) => new V3(w.x + OriginX, w.y * camS + w.z * camC + OriginY, -w.y * camC + w.z * camS);
    static V2 Ground(V3 w) => new V2(w.x + w.z * 0.24f + OriginX, (w.y - w.z * 0.02f) * camS + OriginY - 1);
    V2 Flat(V3 p) { var q = Proj(World(p)); return new V2(q.x, q.y); }
    V3 H(float f, float l, float u) => pose.head + (F * f + L * l + U * u) * hs;

    void Add(V3 a, float ra, V3 b, float rb, Part part, float k, V3? up = null, float t0 = 0, float t1 = 1, float side = 0)
    {
        V3 wa = World(a), wb = World(b); V2 ga = Ground(wa), gb = Ground(wb);
        o.prims.Add(new Prim { a = new V4(Proj(wa), ra), b = new V4(Proj(wb), rb), sh = new V4(ga.x, ga.y, gb.x, gb.y), up = new V4(ViewDir(up ?? new V3(0, 0, 1)), k), info = new V4((float)part, t0, t1, side) });
    }
    void Leg(V3 root, V3 paw, bool front, float grip = 0)
    {
        // Drop the elbow under the raised wrist and turn the toes toward the screen.
        float curl = grip * smooth((paw.z - 14) / 18);
        var knee = V3.Mix(root, paw, .52f) + new V3(front ? -2 - 3 * grip : 4, 0, -8 * curl);
        var foot = paw + new V3(3.2f - 1.9f * curl, 0, 2.5f * curl);
        Add(root, (front ? 8 : 9.4f) * legK, knee, 6.7f * legK, front ? Part.foreleg : Part.hindleg, 6, t1: 0.5f);
        Add(knee, 6.7f * legK, paw, 6 * legK, front ? Part.forelow : Part.hindlow, 4, t0: 0.5f);
        // The palm faces forward. From behind, only the fur on the back
        // of the raised paw should be visible.
        float palm = grip * smooth((paw.z - 26) / 18);
        Add(paw, (6.2f + .65f * palm) * legK, foot, (6 + 1.2f * palm) * legK, Part.paw, 2, side: palm * smooth(-sh));
        if (Style.OnlyBlackCat)
        {
            // Rotate the toe row with the wrist, keeping its bases behind the pad.
            float twist = grip * smooth((paw.z - 12) / 14);
            var across = V3.Mix(new V3(0, 1, 0), new V3(.71f, .65f, -.31f), twist);
            for (int i = -1; i <= 1; i++)
            {
                var a = foot + across * (i * 3 * legK) + new V3(1.2f - twist, 0, twist);
                var b = foot + across * (i * 3.3f * legK) + new V3(3.4f - 2 * curl - .95f * twist, 0, -.5f + 3 * curl + .9f * twist);
                Add(a, 2.3f * legK, b, 2 * legK, Part.paw, 1);
            }
        }
        if (includeBones) o.bones.Add(new[] { Flat(root), Flat(knee), Flat(paw), Flat(foot) });
    }

    // Each row is a quadratic arc in the head frame, in H() units. Upper
    // hairs skim the cheek, lower ones fall away from the whisker pads.
    static readonly (float rootL, float rootU, float lift, float span, float drop, float light)[] Vibrissae = {
        (5.5f, -7.6f,  1.8f, 26,  2, .58f),
        (4.3f, -8.2f,  1.0f, 32,  5, .94f),
        (6.2f, -8.1f,   .4f, 24,  7, .49f),
        (4.9f, -9.0f,   .1f, 31, 11, .80f),
        (6.1f, -9.3f,  -.8f, 25, 14, .60f),
        (3.9f, -9.5f, -1.8f, 27, 20, .94f),
        (5.2f,-10.1f, -3.6f, 20, 19, .67f),
        (3.6f,-10.6f, -4.3f, 15, 21, .44f)
    };

    // Append last: the shader tests each arc against the finished depth.
    void Whiskers()
    {
        for (int side = -1; side <= 1; side += 2)
        {
            for (int i = 0; i < Vibrissae.Length; ++i)
            {
                var h = Vibrissae[i];
                // Break bilateral symmetry without changing the shape between frames.
                float bias = side * sin(2.4f * i + .75f);
                float span = h.span * (1 + .072f * bias);
                float l = side * h.rootL, z = h.rootU + .19f * bias;
                float x = 21.5f - .62f * (h.rootL - 4);
                V3 a = Proj(World(H(x, l, z)));
                V3 c = Proj(World(H(x + 4.4f + bias, l + side * span * .54f, z + h.lift + .65f * bias)));
                V3 b = Proj(World(H(x + 5.6f + 2 * bias, l + side * span, z - h.drop + 1.25f * bias)));
                // Store the control point relative to a so canvas crops and subpixel
                // translations in Renderer.Try only need to move the two endpoints.
                float radius = .094f * hs;
                o.prims.Add(new Prim {
                    a = new V4(a, radius), b = new V4(b, radius * .14f),
                    up = new V4(c - a, 0), info = new V4((float)Part.whisker, h.light * (1 + .09f * bias), side, 0)
                });
            }
        }
    }

    static readonly V3 toe = new V3(5, 0, -4);
    V3 PawTip => V3.Mix(pose.fl, pose.fr, pawBlend) + toe;

    // Screen X/Y determine two of the three wrist coordinates. Resolve the
    // remaining depth along the camera ray, keeping the wrist inside a
    // sphere around the shoulder. This permits a high tap at the top edge
    // without dividing the full vertical displacement by the ground slope.
    V3 ReachInView(V2 target)
    {
        V3 wrist = V3.Mix(pose.fl, pose.fr, pawBlend);
        V3 shoulder = pose.chest + new V3(0, 6 - 12 * pawBlend, -3);
        V2 centre = Flat(shoulder + toe);
        float x = target.x - centre.x, y = target.y - centre.y;
        const float radius = 40, norm = camS * camS + camC * camC;
        float length = hypot(x, y);
        if (length > radius) { x *= radius / length; y *= radius / length; }
        float depthLimit = (float)Math.Sqrt(max(0, (radius * radius - x * x) * norm - y * y));
        V3 arm = World(wrist) - World(shoulder);
        float depth = arm.z * camS - arm.y * camC;
        // A raised paw passes in front of the chin on the way up.
        depth += (depthLimit - depth) * smooth((y - 2) / 20);
        float height = 1 + pose.squash, width = 1 - pose.squash * .5f;
        float floor = ((5 - shoulder.z) * height * norm - y * camC) / camS;
        depth = clamp(max(depth, floor), -depthLimit, depthLimit);
        float forward = (y * camS - depth * camC) / norm;
        float up = (y * camC + depth * camS) / norm;
        return shoulder + new V3((x * ch + forward * sh) / width,
            (forward * ch - x * sh) / width, up / height);
    }

    void AlignPaw(V2 target, Animator a)
    {
        float t = a.t;
        bool dragging = a.act == Act.drag;
        // Allow the paw to land before pinning the tip. Projecting a raised
        // paw to the floor magnifies its height by 1 / camS.
        float contact = dragging ? (a.carryGrip ? 1 : smooth((t - .06f) / .08f)) :
            smooth((t - .085f) / .065f) * (1 - smooth((t - .25f) / .05f));
        if (contact <= 0 || rolling) return;
        if (a.reachBlend > 0)
        {
            var wrist = ReachInView(target);
            var apart = new V3(0, 10, 0);
            float w = contact * a.reachBlend;
            if (pawBlend < 1) pose.fl = V3.Mix(pose.fl, wrist + apart * pawBlend, w);
            if (pawBlend > 0) pose.fr = V3.Mix(pose.fr, wrist - apart * (1 - pawBlend), w);
            if (a.reachBlend == 1) return;
        }
        V2 tip = Flat(PawTip);
        float scale = 1 - pose.squash * .5f;
        float wx = (target.x - tip.x) / scale, wy = (target.y - tip.y) / (camS * scale);
        var delta = new V3(wx * ch + wy * sh, -wx * sh + wy * ch, 0);
        // Only refine a nearby tap. Fade back to the authored pose when
        // pursuit lags behind, including sideways motion in the ground plane.
        float reach = dragging ? 1 - smooth((delta.Length - 22) / 9) :
                                 1 - smooth((delta.Length - 16) / 18);
        delta *= contact * reach;
        if (pawBlend < 1) pose.fl += delta;
        if (pawBlend > 0) pose.fr += delta;
    }

    // When a held tap becomes a drag, the other paw closes around the
    // pointer. Move the grip from the planted paw to the midpoint.
    static Rig Project(Animator a, RigFrame output, bool bones) =>
        new Rig(output, bones, a.pose, a.bodyHeading + a.spin, a.act,
            a.carryGrip ? .5f * smooth(a.t / .10f) : .5f);

    // The centre of the skull in screen units relative to the feet.
    // Use the same shape, pose and camera as the draw path, without
    // constructing a frame or allocating any geometry for hit testing.
    public static V2 HeadOffset(Animator a)
    {
        var rig = Project(a, null, false);
        var head = rig.Flat(rig.pose.head);
        return new V2(head.x - OriginX, head.y - OriginY);
    }

    // Start the next spring at the visible wrists. Shape translates the
    // wrists with the chest, so the correction is identical in pose space.
    public static Pose PlantedPose(Animator a, V2 target)
    {
        var rig = Project(a, null, false);
        var fl = rig.pose.fl; var fr = rig.pose.fr;
        rig.AlignPaw(target, a);
        var p = a.pose;
        p.fl += rig.pose.fl - fl;
        p.fr += rig.pose.fr - fr;
        return p;
    }

    // A snapshot is independently owned. BuildInto returns borrowed storage
    // that is valid only until its owner projects the next frame.
    public static RigFrame Build(Animator a, Style s) => BuildInto(new RigFrame(), a, s, true);

    public static RigFrame BuildInto(RigFrame output, Animator a, Style s, bool bones = false)
    {
        output.Reset();
        var rig = Project(a, output, bones);
        if (a.pawContact is V2 target) rig.AlignPaw(target, a);
        return rig.Run(s, a.eyes, a.act == Act.loading ? frac(a.time * 1.1f) : -1, a.time, 1);
    }

    public static RigFrame Build(Pose pose, Style s, float heading, EyeMode eyes, float spinner, float time, float shadow = 1) =>
        new Rig(new RigFrame(), true, pose, heading).Run(s, eyes, spinner, time, shadow);

    RigFrame Run(Style s, EyeMode eyes, float spinner, float time, float shadow)
    {
        // Torso
        var axis = (pose.chest - pose.hip).Unit;
        var dorsal = (new V3(-axis.z, 0, axis.x) + new V3(0, 0, 0.001f)).Unit;
        float hr = pose.hipR * s.chub, cr = pose.chestR * s.chub;
        Add(pose.hip, hr, pose.chest, cr, Part.body, 0, dorsal);

        // Head frame
        float cyaw = cos(pose.headYaw), syaw = sin(pose.headYaw), cp = cos(pose.headPitch), sp = sin(pose.headPitch), cr2 = cos(pose.headRoll), sr = sin(pose.headRoll);
        F = new V3(cyaw * cp, syaw * cp, sp); V3 L0 = new V3(-syaw, cyaw, 0), U0 = V3.Cross(F, L0);
        L = L0 * cr2 + U0 * sr; U = U0 * cr2 - L0 * sr; hs = s.head * 1.1f;
        var neckEnd = V3.Mix(pose.chest, pose.head, 0.6f);
        Add(pose.chest, cr * 0.92f, neckEnd, (Style.OnlyBlackCat ? 15f : 13f) * hs, Part.neck, 9, dorsal);
        float R = 19 * hs;
        Add(H(-1.5f, 0, 0.5f), 18 * hs, H(3, 0, -3), 16 * hs, Part.head, 8, U);
        if (Style.OnlyBlackCat)
        {
            Add(H(-1, -6.5f, 4.5f), 13.5f * hs, H(-1, 6.5f, 4.5f), 13.5f * hs, Part.head, 2, U);
            Add(H(2, -5.9f, -3.3f), 16.6f * hs, H(2, 5.9f, -3.3f), 16.6f * hs, Part.head, 4, U);
            Add(H(6, 0, -6), 13.6f * hs, H(16.7f, 0, -7.8f), 5.85f * hs, Part.muzzle, 2.6f, U);
        }
        bool fox = s.animal == Animal.fox;
        if (fox || s.animal == Animal.dog) Add(H(8, 0, -6), 10 * hs, H(fox ? 23 : 19, 0, -7), (fox ? 3.2f : 7) * hs, Part.muzzle, 5, U);
        if (s.animal == Animal.bear) Add(H(8, 0, -6), 9 * hs, H(15, 0, -6), 7 * hs, Part.muzzle, 3, U);

        // Ears
        float e = s.ears;
        for (int side = 1; side >= -1; side -= 2)
        {
            float back = clamp(pose.earBack + max(0, side * pose.earFlick), -.15f, 1);
            if (s.animal == Animal.bunny)
            {
                float flop = 0.12f + back * 0.7f;
                V3 mid = H(-3 - 18 * flop, side * 9, 12 + 22 * e), tip = H(-4 - 46 * flop, side * (11 + 6 * flop), 10 + 46 * e * (1 - flop * 0.5f));
                Add(H(-1, side * 7, 11), 6, mid, 7.2f, Part.ear, 5, F, 0, 0.5f, side);
                Add(mid, 7.2f, tip, 3.6f, Part.ear, 3, F, 0.5f, 1, side);
            }
            else if (s.animal == Animal.bear) Add(H(-2, side * 12, 12), 7 * e, H(-3 - 4 * back, side * 14, 17), 7 * e, Part.ear, 2, F, side: side);
            else if (s.animal == Animal.dog)
            {
                Add(H(-2, side * 13, 12), 6, H(-3 - 6 * back, side * 20, 6), 7.5f * e, Part.ear, 3, F, t1: 0.5f, side: side);
                Add(H(-3 - 6 * back, side * 20, 6), 7.5f * e, H(-2 - 12 * back, side * 21, 6 - 15 * e), 6 * e, Part.ear, 2, F, t0: 0.5f, side: side);
            }
            else
            {   // Two bones, wide in the middle, for a leaf shape instead of a spike.
                float wide = Style.OnlyBlackCat ? 4f : 0f;                          // a real cat's ears sit out at the sides of the head
                float tall = ((Style.OnlyBlackCat ? 20.7f : 24) - 6 * back) * e * (1 - pose.tuck * 0.55f);
                V3 mid = H(-2.5f - 4 * back, side * (11 + 2 * back + wide * 1.38f), 9 + tall * 0.5f), tip = H(-4 - 11 * back, side * (13 + 6 * back + wide * 2.45f), 9 + tall);
                Add(H(-2, side * (9 + wide * 0.7f), 7), 10.5f * earK, mid, (Style.OnlyBlackCat ? 6.45f : 6.9f) * earK, Part.ear, 6, F, 0, 0.5f, side);
                Add(mid, (Style.OnlyBlackCat ? 6.45f : 6.9f) * earK, tip, (Style.OnlyBlackCat ? 1.22f : 1.5f + pose.tuck * 3) * earK, Part.ear, 5, F, 0.5f, 1, side);
            }
        }

        Leg(pose.chest + new V3(0, 6, -3), pose.fl, true, clamp01(pose.grip));
        Leg(pose.chest + new V3(0, -6, -3), pose.fr, true, clamp01(-pose.grip));
        Leg(pose.hip + new V3(-1, 7, -3), pose.hl, false); Leg(pose.hip + new V3(-1, -7, -3), pose.hr, false);

        // Tail
        var tp = pose.hip + pose.tailBase; float el = pose.tailUp, sd = pose.tailSide;
        const int segments = 18;
        bool shortTail = s.animal == Animal.bunny || s.animal == Animal.bear;
        V2[] tail = null;
        if (includeBones)
        {
            tail = new V2[shortTail ? 2 : segments + 2];
            tail[0] = Flat(pose.hip); tail[1] = Flat(tp);
        }
        if (shortTail)
        {
            var n = pose.hip + new V3(-hr * 0.95f, 0, 4);
            Add(n, 7 * s.tail, n + new V3(-1, 0, 1), 7 * s.tail, s.animal == Animal.bunny ? Part.white : Part.tail, 1);
        }
        else
        {
            float seg = 60 * s.tail * (1 - pose.tuck * 0.55f) / segments;
            float Rad(float t) => (5.2f - 2.2f * t + (s.fluff - 1) * 4.2f * sin(PI * min(1, 0.12f + t * 0.86f)) + (t == 0 ? 0.8f : 0)) * tailK;
            for (int i = 0; i < segments; i++)
            {
                var q = tp + new V3(-cos(el) * cos(sd), cos(el) * sin(sd), sin(el)) * seg;
                if (!rolling) q.z = max(q.z, 4.5f);
                float t0 = (float)i / segments, t1 = (float)(i + 1) / segments;
                Add(tp, Rad(t0), q, Rad(t1), Part.tail, i == 0 ? 7 : 1.5f, new V3(-1, 0, 0), t0, t1);
                tp = q;
                if (includeBones) tail[i + 2] = Flat(q);
                // Curls more towards the tip, with a slow wave running down it.
                float w = (float)i / (segments - 1), share = 7f / segments * (0.55f + 0.9f * w);
                el += pose.tailCurl * 1.16f * share; sd += (pose.tailSideCurl + pose.tailWave * sin(time * 3.2f - w * 3.4f)) * share;
            }
        }

        // Accessories
        if (s.accessory == Accessory.collar || s.accessory == Accessory.bow)
        {
            V3 n = V3.Mix(pose.chest, pose.head, 0.42f), f = (pose.head - pose.chest).Unit, fw = (new V3(f.z, 0, -f.x) + new V3(0.001f, 0, 0)).Unit;
            float r = 12.6f * max(s.chub, hs); var prev = n + fw * (r * 0.9f);
            for (int i = 1; i <= 10; i++) { float a = i / 10f * 2 * PI; var q = n + (fw * (cos(a) * 0.9f) + new V3(0, 1, 0) * sin(a)) * r; Add(prev, 2.6f, q, 2.6f, Part.acc, 0); prev = q; }
            var c = n + fw * (r + 2.5f) - f;
            if (s.accessory == Accessory.collar) Add(c - f * 2.5f, 4, c - f * 3, 4, Part.white, 0);
            else
            {
                foreach (float y in new[] { 1f, -1f }) Add(c + new V3(0, y, 0), 1.6f, c + new V3(0, y * 8.5f, 0) + f * 0.5f, 5, Part.acc, 0);
                Add(c + fw * 2, 2.6f, c + fw * 2, 2.5f, Part.white, 0);
            }
        }
        else if (s.accessory == Accessory.santa)
        {
            float tilt = sin(time * 2) * 2; var prev = H(1, 12.5f, 14.5f);
            for (int i = 1; i <= 10; i++) { float a = i / 10f * 2 * PI; var q = H(1 + 10 * -sin(a), 12.5f * cos(a), 14.5f); Add(prev, 3.6f, q, 3.6f, Part.white, 0); prev = q; }
            Add(H(0, 0, 17), 11.5f, H(-5, 4, 33), 5.5f, Part.acc, 0);
            Add(H(-5, 4, 33), 5.5f, H(-12, 14 + tilt, 34), 2.6f, Part.acc, 1);
            Add(H(-13, 18 + tilt, 30), 4.8f, H(-13, 18 + tilt, 30.1f), 4.8f, Part.white, 0);
        }

        // Face frame, colours and switches for the shader
        var hc = Proj(World(H(1.2f, 0, 0))); var fur = Style.Vec(s.fur); float lum = fur.x * 0.3f + fur.y * 0.59f + fur.z * 0.11f;
        float Line(float x) => lum < 0.25f ? x + (1 - x) * 0.26f : x * 0.72f;
        o.u.headC = new V4(hc, R); o.u.headF = new V4(ViewDir(F), 0); o.u.headL = new V4(ViewDir(L), 0); o.u.headU = new V4(ViewDir(U), 0);
        if (Style.OnlyBlackCat) Whiskers();
        o.u.fur = fur; o.u.fur2 = Style.Vec(s.fur2); o.u.eye = Style.Vec(s.eye); o.u.pupil = Style.Vec(s.pupil);
        o.u.outline = Style.Vec(s.outline); o.u.inner = Style.Vec(s.inner); o.u.acc = Style.Vec(s.accessoryColor);
        o.u.line = new V4(Line(fur.x), Line(fur.y), Line(fur.z), 1);
        o.u.p1 = new V4((int)s.pattern, 3.4f * s.outlineWidth, (int)eyes, pose.eyeOpen);
        o.u.p2 = new V4(pose.mouth, spinner, s.nose ? 1 : 0, s.eyeSize);
        o.u.p3 = new V4(0.17f * shadow, s.pupilSize, (int)s.animal, Style.OnlyBlackCat ? 1 : 0);
        // Project one screen-space gaze into the moving head frame. Both
        // pupils use the same offset, including when the head is tilted.
        o.u.gaze = new V4(.15f * Gaze(o.u.headL), .11f * Gaze(o.u.headU), 0, 0);
        o.u.view.z = o.prims.Count; o.u.view.w = time;
        o.head = new V2(hc.x, hc.y); o.earTop = new V2(hc.x, max(Flat(H(-4, 13, 38)).y, Flat(H(-4, -13, 38)).y));
        o.paw = Flat(PawTip);
        if (!includeBones) return o;
        o.bones.Add(tail);
        o.bones.Add(new[] { Flat(pose.hip), Flat(V3.Mix(pose.hip, pose.chest, 0.5f)), Flat(pose.chest), Flat(neckEnd), Flat(pose.head) });
        o.bones.Add(new[] { Flat(pose.head), Flat(H(-2, 9, 14)), Flat(H(-4, 13, 36)) }); o.bones.Add(new[] { Flat(pose.head), Flat(H(-2, -9, 14)), Flat(H(-4, -13, 36)) });
        return o;
    }

    float Gaze(V4 axis) => pose.gazeX * axis.x + pose.gazeY * axis.y;
}
