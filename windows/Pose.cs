using System;
using System.Runtime.InteropServices;
using static M;

enum Act { idle, walk, run, sit, loading, sleep, wake, leftPaw, rightPaw, bothPaws, drag, fall, purr, stretch, meow, roll, play, pushUp, pushDown, leap }
enum EyeMode { open = 0, happy = 1, closed = 2, dizzy = 3, pet = 4 }

static class Acts
{
    public static string Label(this Act a) => Lang.L("move." + a);
    /// Length of one play; null = lasts as long as the situation does.
    public static float? Duration(this Act a)
    {
        switch (a)
        {
            case Act.leftPaw: case Act.rightPaw: return 0.42f;
            case Act.bothPaws: return 0.5f;
            case Act.fall: return 2.6f;
            case Act.purr: return 1.12f;
            case Act.leap: return Animator.LeapTime;
            case Act.stretch: return 1.3f;
            case Act.wake: return 0.9f;
            case Act.meow: return 1.1f;
            default: return null;
        }
    }
}

/// Joint positions in cat space: x forward, y left, z up. Plain floats only, so the springs can walk over the memory.
[StructLayout(LayoutKind.Sequential)]
struct Pose
{
    public V3 hip, chest, head, fl, fr, hl, hr, tailBase;
    public float headYaw, headPitch, headRoll, earBack, tailUp, tailCurl, tailSide, tailSideCurl, rollX, rollY, lift, hipR, chestR, eyeOpen, mouth, tuck, squash, tailWave, grip;  // grip is signed: left +, right -
    public float gazeX, gazeY, earFlick; // screen direction, then signed left/right ear movement

    public static readonly Pose Rest = new Pose {
        hip = new V3(-17, 0, 33), chest = new V3(11, 0, 34), head = new V3(23, 0, 58), fl = new V3(13, 7, 5), fr = new V3(13, -7, 5), hl = new V3(-20, 7.5f, 5), hr = new V3(-20, -7.5f, 5), tailBase = new V3(-11, 0, 7),
        headPitch = 0.24f, tailUp = 0.98f, tailCurl = 0.135f, hipR = 14.5f, chestR = 13.5f, eyeOpen = 1, tailWave = 0.1f };
    static V3 All(float x) => new V3(x, x, x);
    /// How fast each joint follows its target, and how much it swings past (1 = not at all). Loose parts swing most.
    static readonly Pose Speed = new Pose {
        gazeX = 3.2f, gazeY = 3.2f, earFlick = 1.85f,
        hip = All(1), chest = All(1), head = All(0.82f), fl = All(1.5f), fr = All(1.5f), hl = All(1.5f), hr = All(1.5f), tailBase = All(1),
        headYaw = 0.8f, headPitch = 0.8f, headRoll = 0.7f, earBack = 0.95f, tailUp = 0.55f, tailCurl = 0.42f, tailSide = 0.5f, tailSideCurl = 0.4f,
        rollX = 0.8f, rollY = 0.8f, lift = 1, hipR = 1, chestR = 1, eyeOpen = 2, mouth = 1.4f, tuck = 1.2f, squash = 0.9f, tailWave = 0.6f, grip = 1.35f };
    static readonly Pose Calm = new Pose {
        gazeX = .9f, gazeY = .9f, earFlick = .78f,
        hip = All(0.68f), chest = All(0.68f), head = All(0.55f), fl = All(1), fr = All(1), hl = All(1), hr = All(1), tailBase = All(1),
        headYaw = 0.6f, headPitch = 0.5f, headRoll = 0.5f, earBack = 0.35f, tailUp = 0.75f, tailCurl = 0.7f, tailSide = 0.5f, tailSideCurl = 0.55f,
        rollX = 0.8f, rollY = 1, lift = 0.8f, hipR = 0.6f, chestR = 0.6f, eyeOpen = 1, mouth = 0.7f, tuck = 1, squash = 0.34f, tailWave = 1, grip = 1 };

    /// Moves `a` towards `goal` as if every joint hung on a spring.
    public static unsafe void Spring(ref Pose a, ref Pose v, Pose goal, float rate, float dt)
    {
        int steps = Math.Max(1, (int)Math.Ceiling(dt * 240)); float h = dt / steps;
        Pose speed = Speed, calm = Calm;
        fixed (Pose* pa = &a, pv = &v)
        {
            float* x = (float*)pa, u = (float*)pv, g = (float*)&goal, s = (float*)&speed, c = (float*)&calm;
            for (int i = 0; i < sizeof(Pose) / 4; i++)
            {
                float w = rate * s[i];
                for (int n = 0; n < steps; n++) { u[i] = (u[i] + w * w * h * (g[i] - x[i])) / (1 + 2 * c[i] * w * h); x[i] += u[i] * h; }
            }
        }
    }
}

/// Turns "what the cat is doing" into a pose, blending smoothly between moves.
sealed class Animator
{
    public Act act = Act.idle;
    public float t, time;
    public Pose pose = Pose.Rest;
    Pose motion;                    // how fast every joint is moving
    public float turnRate, push;    // set by the follower: turning speed, and speeding up (+) or braking (-)
    public V2 glance;
    public float lookDown, brake, drowsy;
    public float heading = -2.3f;   // ground angle; 0 = right, -pi/2 = towards the viewer
    public float phase;             // walk cycle
    public float gait = 1.3f;       // cycles per second, set by the follower
    public float tapStride;         // how much locomotion to retain while tapping
    public float dragStride = 1;    // live dragging fades the rear steps at a stop
    public bool tapping => act == Act.leftPaw || act == Act.rightPaw || act == Act.bothPaws;
    public bool held;               // button still down: keep the paw on the ground
    public V2? pawContact;          // canvas point under the pointer during the contact frames
    public float reachBlend, reachHeight; // constrained reach weight and height in rig units
    public bool carryGrip { get; private set; }
    public float rollAngle, rollSpeed = 5, loudness = 0.7f;
    float blinkAt = 2, twitchAt = 3, twitchSide = 1;
    public Plaything toys = Plaything.yarn, toy = Plaything.yarn;     // what it may play with, and the toy in use
    public float toyTime, toyShow;      // it pops in, and shrinks away when play stops

    public const float LeapTime = .56f;
    public int leapSide { get; private set; }
    float leapHeading, stroke;
    const float PreviewStrokeRate = 1.95f;
    public const float PageHeading = 2.24f;  // upper left, away from the viewer (+Y)
    public static float PageTurnTime(float from) => .04f + .06f * abs(wrapAngle(PageHeading - from));
    static bool Paging(Act a) => a == Act.pushUp || a == Act.pushDown;

    // Page activity can outlast the paw stroke. Pivot about the feet and
    // keep the pursuit heading independent so clicks stay within reach.
    public bool atPage { get; private set; }
    float turnFrom, turnTime, turnLength;
    public static float TurnStep(float from, float to, double dt)
    {
        float limit = (float)dt * 15;
        return clamp(wrapAngle(to - from) * (float)(1 - Math.Exp(-18 * dt)), -limit, limit);
    }
    public float bodyHeading
    {
        get
        {
            if (turnTime >= turnLength) return atPage ? PageHeading : heading;
            if (!atPage) return turnFrom;
            return wrapAngle(turnFrom + wrapAngle(PageHeading - turnFrom) * smooth(turnTime / turnLength));
        }
    }
    // Integrate the visible turn from the previous frame. Re-evaluating a
    // shortest arc from a fixed origin can switch sides as the target moves.
    void AdvanceTurn(float dt, float? aim)
    {
        if (atPage || turnTime >= turnLength) { turnTime += dt; return; }
        if (aim is float direction && (act == Act.idle || act == Act.walk || act == Act.run || act == Act.drag))
        {
            turnFrom = wrapAngle(turnFrom + TurnStep(turnFrom, direction, dt));
            if (abs(wrapAngle(heading - turnFrom)) < .002f) turnTime = turnLength;
            return;
        }
        // Finish the pivot in time for a click, using just the remaining arc.
        float before = smooth(turnTime / turnLength);
        turnTime += dt;
        float weight = (smooth(turnTime / turnLength) - before) / max(.000001f, 1 - before);
        turnFrom = wrapAngle(turnFrom + wrapAngle(heading - turnFrom) * weight);
    }
    public float leapTravel
    {
        get
        {
            // Ease into and out of a near-constant horizontal flight.
            float u = clamp01((t / LeapTime - .09f) / .75f);
            const float ramp = .16f;
            if (u < ramp) return u * u / (2 * ramp * (1 - ramp));
            if (u > 1 - ramp) return 1 - (1 - u) * (1 - u) / (2 * ramp * (1 - ramp));
            return (u - .5f * ramp) / (1 - ramp);
        }
    }
    // Settle offscreen without resetting the blink and breathing clocks.
    public void ResetToIdle()
    {
        play(Act.idle, true);
        turnTime = turnLength;
        motion = default; toyShow = 0;
        pose = target();
    }

    public void StartLeap(int side)
    {
        play(Act.leap, true);
        leapSide = side; UpdateLeap();
    }

    void UpdateLeap()
    {
        float u = clamp01(t / LeapTime);
        float flight = clamp01((u - .14f) / .60f);
        pose.lift = 4 * 34 * flight * (1 - flight);
        motion.lift = 0;
        // Land along the shortest arc to the saved heading, including rear views.
        float launch = leapSide < 0 ? -.29f : -PI + .29f;
        float turn = wrapAngle(leapHeading - launch);
        heading = u >= 1 ? leapHeading : wrapAngle(launch + turn * smooth((u - .58f) / .40f));
    }

    int pets;
    public float petSide = 1; // screen side of the hand at the end of the stroke
    public bool seatedPet => act == Act.purr && (pets & 1) == 0;
    float? duration => seatedPet ? 1.55f : act.Duration();
    public bool finished => duration is float d && t >= d;

    public void play(Act a, bool restart = false, bool stayAtPage = false)
    {
        bool toPage = Paging(a) || stayAtPage;
        if (a == act && !restart && toPage == atPage) return;
        // Preserve the projected wrists when releasing or changing grip.
        bool planted = act == Act.leftPaw && t >= .15f && t <= .25f && pawContact.HasValue;
        if (pawContact is V2 contact)
        {
            pose = Rig.PlantedPose(this, contact);
            pawContact = null;
        }
        carryGrip = a == Act.drag && planted;
        if (act == Act.leap) { heading = leapHeading; pose.lift = motion.lift = 0; }
        // A kick of squash and stretch sells the change of move.
        if (act == Act.run && (a == Act.idle || a == Act.walk) || act == Act.roll) motion.squash -= 2.6f;
        else if (a == Act.run) motion.squash -= 1.6f;
        else if ((a == Act.sit && !Paging(act)) || a == Act.sleep) motion.squash -= 1.4f;
        else if (a == Act.meow) motion.squash += 1.8f;
        else if (a == Act.bothPaws) motion.squash += 2.4f;
        else if (a == Act.stretch || a == Act.wake) motion.squash += 1;
        if (toPage != atPage || (Paging(a) && !Paging(act)) || (!toPage && turnTime < turnLength))
        {
            turnFrom = bodyHeading; turnTime = 0;
            turnLength = toPage ? PageTurnTime(turnFrom) :
                a == Act.idle ? .23f : a == Act.leap ? 0 : .09f;
            // Spend more of the paw lift on a large pivot. Finish before
            // the fingertip is pinned at 150 ms, including a held press.
            if (!toPage && (a == Act.leftPaw || a == Act.rightPaw || a == Act.bothPaws))
                turnLength += .05f * smooth((abs(wrapAngle(heading - turnFrom)) - .85f) / 1.8f);
        }
        atPage = toPage;
        act = a; t = 0;
        if (a == Act.leap)
        {
            leapHeading = heading; leapSide = cos(heading) <= 0 ? -1 : 1;
            pose = Pose.Rest; motion = default; toyShow = 0; UpdateLeap();
        }
        if (a == Act.purr) pets++;
        if (a == Act.roll) rollAngle = 0;
        if (a == Act.play) toy = toys.Pick();
    }
    public void seek(float x)
    {
        t = x; toyTime = x; toyShow = act == Act.play ? 1 : 0; time = x;
        phase = x * gait; rollAngle = x * rollSpeed; stroke = frac(x * PreviewStrokeRate);
        turnTime = turnLength + 1;
        pose = target(); motion = default;
        if (act == Act.leap) UpdateLeap();
    }

    public void step(float dt, float? wheelStroke = null, float? travelAim = null)
    {
        time += dt;
        // While the button is held, freeze the tap at the moment of contact.
        t = held && tapping ? min(.16f, t + dt) : t + dt;
        if (duration is float d && t > d) t = d;
        if (act == Act.play) toyTime = t;
        toyShow += ((act == Act.play ? 1 : 0) - toyShow) * (1 - (float)Math.Exp(-(act == Act.play ? 9 : 16) * dt));
        phase = frac(phase + gait * dt);
        if (act == Act.roll) rollAngle += rollSpeed * dt; // manual preview only
        AdvanceTurn(dt, travelAim);
        if (Paging(act)) stroke = wheelStroke ?? frac(max(0, t - turnLength) * PreviewStrokeRate);
        if (time > blinkAt + 0.16f) blinkAt = time + (float)random(1.8, 4.5);
        if (time > twitchAt + .36f) { twitchAt = time + (float)random(4.5, 9); twitchSide = -twitchSide; }
        float rate = 19;
        switch (act)
        {
            case Act.leftPaw: case Act.rightPaw: case Act.bothPaws: rate = 46; break;
            case Act.leap: rate = 43; break;
            case Act.pushUp: case Act.pushDown: rate = 45; break;
            case Act.walk: case Act.run: case Act.drag: case Act.roll: rate = 34; break;
            case Act.sleep: case Act.sit: case Act.loading: rate = 11; break;
            case Act.play: rate = 24; break;
        }
        // Whole-body rotations wrap, so unwind them before blending back.
        if (act != Act.roll && abs(pose.rollY) > PI) { pose.rollY = wrapAngle(pose.rollY); motion.rollY = 0; }
        var goal = target();
        Pose.Spring(ref pose, ref motion, goal, rate, min(dt, 0.05f));
        if (act == Act.roll) { pose.rollY = goal.rollY; motion.rollY = 0; }
        if (act == Act.leap) UpdateLeap();
        pose.squash = clamp(pose.squash, -0.22f, 0.2f); pose.eyeOpen = clamp01(pose.eyeOpen); pose.mouth = max(0, pose.mouth); pose.tuck = clamp01(pose.tuck);
        pose.earBack = clamp(pose.earBack, -0.15f, 1);
        if (act != Act.roll)
        {
            // A standing cat can lower the tail behind its legs. Keep the
            // same travel limit on release so the first walking frame is smooth.
            pose.tailUp = max(Style.OnlyBlackCat ? -1.30f : -.35f, pose.tailUp);
            pose.tailCurl = max(-.12f, pose.tailCurl);
        }
    }

    public EyeMode eyes
    {
        get
        {
            switch (act)
            {
                case Act.sleep: return t > 0.8f ? EyeMode.closed : EyeMode.open;
                case Act.purr: return Style.OnlyBlackCat ? EyeMode.pet : EyeMode.open;
                case Act.meow: return EyeMode.happy;
                case Act.fall: return EyeMode.dizzy;
                case Act.play: return toy.Happy(t) ? EyeMode.happy : EyeMode.open;
                case Act.wake: return t < 0.55f ? EyeMode.closed : EyeMode.open;
                case Act.stretch: return t > 0.35f && t < 0.95f ? EyeMode.closed : EyeMode.open;
                default: return EyeMode.open;
            }
        }
    }
    /// Only the dizzy fall spins the body around its vertical axis.
    public float spin => act == Act.fall ? smooth(t / 0.8f) * 4 * PI : 0;
    float viewSide => cos(heading) <= 0 ? 1 : -1;

    V3 foot(float p, float amp, float lift) {
        p = frac(p);
        if (p < 0.55f) { return new V3(amp * (1 - 2 * p / 0.55f), 0, 0); }
        float q = (p - 0.55f) / 0.45f;
        return new V3(amp * (-1 + 2 * smooth(q)), 0, lift * sin(PI * q));
    }

    Pose target() {
        var p = Pose.Rest;
        float breathe = sin(time * 2.4f);
        switch (act) {
        case Act.idle: case Act.purr: case Act.meow: case Act.leftPaw: case Act.rightPaw: case Act.bothPaws:
            p.head.z += breathe * 0.7f; p.chest.z += breathe * 0.4f;
            p.tailUp += sin(time * 1.7f) * 0.14f; p.tailCurl += sin(time * 1.7f - 0.9f) * 0.1f; p.tailSide = sin(time * 1.1f) * 0.3f;
        break; case Act.walk: walk(ref p);
        break; case Act.run: run(ref p);
        break; case Act.leap: leap(ref p);
        break; case Act.sit: sit(ref p);
        break; case Act.play: toy.Pose(ref p, t);
        break; case Act.loading:
            sit(ref p);
            p.headRoll = sin(time * 2.6f) * 0.2f; p.head.y = -sin(time * 2.6f) * 2.5f;
        break; case Act.sleep:
            if (t < .45f)
            {
                sit(ref p);
                if (atPage) p.headPitch = .06f;
                NodOff(ref p, 1);
            }
            else loaf(ref p);
            p.eyeOpen = 0;
        break; case Act.wake:
            if (t < 0.12f) { loaf(ref p); } else if (t < 0.65f) { bow(ref p); }
        break; case Act.stretch: if (t < 1.1f) { bow(ref p); p.tailUp += sin(time * 6) * 0.1f; }
        break; case Act.pushUp: case Act.pushDown: pageStroke(ref p);
        break; case Act.drag:
            walk(ref p);
            bow(ref p);
            if (dragStride < 1)
            {
                p.hl = V3.Mix(Pose.Rest.hl, p.hl, dragStride);
                p.hr = V3.Mix(Pose.Rest.hr, p.hr, dragStride);
                p.squash *= dragStride; p.headRoll *= dragStride; p.tailSide *= dragStride;
            }
            p.hip = new V3(-13, 0, 35); p.chest = new V3(15, 0, 24); p.head = new V3(25, 0, 41);
            p.fl = new V3(32, 5, 7); p.fr = new V3(32, -5, 7);
        break; case Act.roll:
            roll(ref p, Style.OnlyBlackCat);
        break; case Act.fall:
            p.tailUp = 0.5f;
            if (t < 0.8f) {
                run(ref p); p.head.z += 4;
            } else if (t < 2.15f) {
                float k = sin(time * 9) * 1.5f;
                p.rollX = PI * 0.9f; p.lift = 2;
                p.hip = new V3(-16, 0, 33); p.chest = new V3(12, 0, 34); p.head = new V3(34, 0, 37); p.headPitch = -0.85f; p.headYaw = 0.35f * viewSide;
                p.fl = new V3(14 + k, 8, 1); p.fr = new V3(10 - k, -8, 1); p.hl = new V3(-20 - k, 8, 1); p.hr = new V3(-16 + k, -8, 1);
                p.tailUp = 0; p.tailCurl = 0.02f;
            } else { loaf(ref p); p.head.z += 8; }
        break;
        }

        switch (act) {
        case Act.leftPaw: case Act.rightPaw: case Act.bothPaws:
            bool both = act == Act.bothPaws; float hit = 0.07f;
            if (t < hit) {   // lift the paw
                var up = new V3(25, 0, 32);
                p.squash = 0.07f;
                if (both) { p.lift = 9; p.fl = up + new V3(4, 6, -6); p.fr = up + new V3(4, -6, -6); p.chest.z += 6; p.head += new V3(0, 0, 5); }
                else {
                    p.chest += new V3(0, 0, 4); p.head += new V3(-2, 0, 4);
                    if (act == Act.leftPaw) { p.fl = up + new V3(0, 7, 0); } else { p.fr = up + new V3(0, -7, 0); }
                }
            } else if (t < 0.3f) {   // and slap it down on the pointer
                p.chest = new V3(16, 0, 26); p.head = new V3(28, 0, 45); p.headPitch = 0.05f;
                if (both || act == Act.leftPaw) { p.fl = new V3(32, 4, 5); }
                if (both || act == Act.rightPaw) { p.fr = new V3(32, -4, 5); }
                p.tailUp = 1.5f; p.squash = both ? -0.12f : -0.07f;
            }
            if (tapStride > 0) continueStride(ref p);
        break; case Act.meow:
            float k = smooth(t / 0.12f) * (1 - smooth((t - 0.8f) / 0.25f));
            p.squash = 0.07f * k; p.headPitch = 0.24f + 0.3f * k; p.head.z += 3 * k; p.mouth = k; p.earBack = 0.35f * k;
        break; case Act.purr: pet(ref p);
        break; default: break;
        }

        if (reachHeight > 23 && (tapping || act == Act.drag))
        {
            // Make room for an overhead reach. Let the pose spring carry
            // the lean through a release or a change of grip.
            float lift = smooth((reachHeight - 23) / 20);
            float side = act == Act.leftPaw ? -1 : act == Act.rightPaw ? 1 : 0;
            p.head += new V3(-9, 9 * side, -10) * lift;
            p.headRoll -= .16f * side * lift;
        }
        if (act == Act.sit || act == Act.loading || act == Act.sleep) {
            // Leave the tail on the same side as the stroke, with the
            // head still looking into the screen as the right paw settles.
            float side = atPage ? -1 : viewSide;
            p.tailSide *= side; p.tailSideCurl *= side;
            if (atPage && act != Act.sleep) p.headPitch = .06f;
        }
        if (act == Act.idle || act == Act.walk || act == Act.run) {
            float lean = push * 6 * (1 - .45f * brake), bend = max(-1, min(1, turnRate * 0.09f));
            p.chest.x -= lean * 0.4f; p.head.x -= lean; p.head.z -= abs(lean) * 0.3f; p.hip.z -= max(0, -lean) * 0.6f; p.earBack += max(0, push) * 0.5f;
            p.tailUp -= push * 0.12f; p.tailSide -= bend * 0.8f; p.tailSideCurl -= bend * 0.05f;
            p.headYaw += bend * 0.35f; p.headRoll -= bend * 0.16f; p.head.y += bend * 3; p.hip.y -= bend * 2;
            if (brake > 0) Brace(ref p);
        }
        if (Style.OnlyBlackCat && (act == Act.idle || act == Act.walk || act == Act.run || tapping))
            LowerTail(ref p);
        if (time > blinkAt && (act == Act.idle || act == Act.sit || act == Act.walk ||
            act == Act.loading || act == Act.play)) p.eyeOpen = 0;
        if (act == Act.idle || act == Act.sit)
        {
            float u = time - twitchAt;
            p.earFlick = twitchSide * (atPage ? .22f : .32f) * smooth(u / .09f) * (1 - smooth((u - .12f) / .24f));
            if (!atPage)
            {
                p.gazeX = glance.x; p.gazeY = max(-1, glance.y - .45f * lookDown);
                float reach = smooth((hypot(glance.x, glance.y) - .45f) / .55f);
                p.headYaw -= sin(bodyHeading) * .065f * glance.x * reach;
                p.headPitch += .045f * glance.y * reach - .16f * lookDown;
                p.head.z -= 1.4f * lookDown;
            }
            if (act == Act.sit && drowsy > 0) NodOff(ref p, drowsy);
        }
        return p;
    }

    // At a frontal angle an upright tail projects between the ears.
    // Lower it in 3D, keeping the natural silhouette at oblique angles.
    void LowerTail(ref Pose p)
    {
        float face = smooth((-sin(bodyHeading) - .806f) / .122f);
        if (face <= 0) return;
        float stride = tapping ? tapStride : act == Act.run || act == Act.walk ? 1 : 0;
        float arc = -1.10f + .04f * sin(time * 1.7f) + stride * (.22f + .06f * cos(phase * 2 * PI));
        p.tailUp += face * (arc - p.tailUp);
        p.tailSide *= 1 - .6f * face;
        p.tailCurl += face * (.175f - .05f * stride + .014f * sin(time * 1.7f - .9f) - p.tailCurl);
        p.tailWave *= 1 - .45f * face;
        p.tailBase.z -= face * 4.5f;
    }

    void Brace(ref Pose p)
    {
        p.fl = V3.Mix(p.fl, new V3(24, 6, 5), brake);
        p.fr = V3.Mix(p.fr, new V3(20, -6, 5), brake);
        p.lift *= 1 - brake;
        p.chest += new V3(1.7f, 0, -2.1f) * brake;
        p.head += new V3(1.4f, 0, -1.8f) * brake;
        p.tailUp -= .16f * brake;
    }

    // Four seconds before a nap: one slow blink, a smaller nod, then
    // settle with the eyes shut. Reuse the same pose going into sleep.
    void NodOff(ref Pose p, float u)
    {
        float blink = smooth((u - .08f) / .18f) * (1 - smooth((u - .30f) / .17f));
        float nod = .47f * blink + smooth((u - .5f) / .5f);
        p.eyeOpen = 1 - .86f * blink - smooth((u - .57f) / .38f);
        p.head += new V3(2.8f, 0, -7.5f) * nod;
        p.chest.z -= 2 * nod;
        p.headPitch -= (atPage ? .27f : .55f) * nod;
        p.headRoll += .08f * nod;
        p.earFlick *= 1 - u;
    }

    // The feet stay planted while the cheek follows the last stroke.
    void pet(ref Pose p)
    {
        float Pulse(float a, float b, float c, float d) =>
            smooth((t - a) / (b - a)) * (1 - smooth((t - c) / (d - c)));
        float look = wrapAngle(-PI / 2 - heading);
        if (seatedPet)
        {
            sit(ref p);
            float tilt = Pulse(.16f, .53f, .94f, 1.43f);
            float swish = Pulse(.08f, .73f, .80f, 1.49f);
            float dx = 5.5f * petSide * tilt;
            p.chest += new V3(dx * .25f * cos(heading), -dx * .25f * sin(heading), 0);
            p.head += new V3(dx * cos(heading), -dx * sin(heading), -1.2f * tilt);
            p.headRoll = -.31f * petSide * tilt;
            p.headPitch += .02f * tilt;
            p.eyeOpen = 1 - .68f * Pulse(.26f, .61f, .77f, 1.23f);
            p.earBack = .05f * tilt;
            p.tailSide = viewSide * (.64f + .69f * swish);
            p.tailSideCurl = viewSide * (.20f + .13f * swish);
        }
        else
        {
            float chin = Pulse(.01f, .35f, .55f, 1.03f);
            float rub = Pulse(.10f, .47f, .54f, 1.01f);
            float tip = Pulse(.16f, .59f, .66f, 1.10f);
            float dx = 10.5f * petSide * rub;
            p.chest += new V3(dx * .20f * cos(heading), -dx * .20f * sin(heading), .6f * chin);
            p.head += new V3(dx * cos(heading), -dx * sin(heading), 2.4f * chin);
            p.headPitch = .28f + .18f * chin;
            p.headRoll = -.34f * petSide * rub;
            p.eyeOpen = 1 - .68f * Pulse(.08f, .34f, .64f, .95f);
            p.earBack = .06f * rub;
            p.tailUp = 1.06f;
            p.tailCurl = .13f + .18f * tip;
            p.tailSide = .14f * petSide * tip;
            p.tailWave = 0;
        }
        p.headYaw = clamp(look, -1.13f, 1.13f);
    }

    // Settle onto the haunches. Fold the wrist to the chest, reach up
    // beside the cheek, brush the screen and fold back between strokes.
    void pageStroke(ref Pose p)
    {
        sit(ref p);
        float u = stroke, ready = smooth((turnTime - turnLength + .025f) / .09f);
        float reach = smooth((u - .06f) / .18f) * (1 - smooth((u - .76f) / .20f));
        float sweep = smooth((u - .31f) / .38f);
        float high = act == Act.pushDown ? 1 - sweep : sweep;
        float press = 4 * sweep * (1 - sweep);
        var folded = new V3(15, -15, 16);
        // Open the right elbow beside the chest so the wrist clears the
        // shoulder in the rear three-quarter view.
        var extended = new V3(6 + 4 * high + 1.5f * press, -41 + 2 * high - 2 * press, 26 + 35 * high);
        var paw = V3.Mix(folded, extended, reach);
        paw.z += 7 * reach * (1 - reach);
        p.fr = V3.Mix(p.fr, paw, ready);
        p.grip = -ready;
        p.chest += new V3(1.5f * reach, 1 + reach, (high - .5f) * 3 * reach);
        p.head += new V3(-1 + reach, 1.5f + reach, -2 + 2 * high * reach);
        p.headYaw = .05f - .12f * reach;
        p.headPitch = .06f + .18f * (high - .5f) * reach;
        p.headRoll = .09f + .05f * reach;
        p.tailSide = -p.tailSide - .04f * sin(time * 3);
        p.tailSideCurl = -p.tailSideCurl;
    }

    // Load the hindquarters, launch, reach with both forepaws, then
    // absorb the landing. Horizontal travel is applied to the whole rig.
    void leap(ref Pose p)
    {
        float u = clamp01(t / LeapTime);
        float crouch = 1 - smooth((u - .07f) / .14f);
        float air = smooth((u - .09f) / .17f) * (1 - smooth((u - .60f) / .16f));
        float land = smooth((u - .61f) / .14f) * (1 - smooth((u - .81f) / .18f));
        float reach = smooth((u - .18f) / .29f) * (1 - smooth((u - .65f) / .20f));
        float kick = smooth((u - .06f) / .20f) * (1 - smooth((u - .39f) / .26f));
        p.hip += new V3(6 * crouch - 4 * kick, 0, -10 * crouch - 8 * land - 3 * air);
        p.chest += new V3(4 * air + 3 * land, 0, -7 * crouch - 8 * land - 2 * air);
        p.head += new V3(7 * air + 2 * land, 0, -11 * crouch - 12 * air - 10 * land);
        p.fl += new V3(24 * reach + 4 * air, 0, 10 * air * (1 - reach) + 3 * air);
        p.fr += new V3(15 * reach + 3 * air, 0, 7 * air * (1 - reach) + 2 * air);
        p.hl += new V3(9 * crouch - 21 * kick + 7 * reach, 0, 3 * air);
        p.hr += new V3(9 * crouch - 13 * kick + 11 * reach, 0, 6 * air);
        p.headPitch = .20f + .04f * kick - .19f * reach;
        p.headYaw = -.29f * cos(heading) * air;
        p.earBack = .25f * air;
        p.tailUp = .90f - .82f * air - .24f * crouch + .19f * land;
        p.tailCurl = .12f - .065f * air;
        p.squash = -.06f * crouch - .09f * land;
    }

    void roll(ref Pose p, bool blackCat)
    {
        if (!blackCat)
        {
            p.hip = new V3(-6, 0, 21); p.chest = new V3(6, 0, 23); p.head = new V3(9, 0, 27); p.hipR = 18.5f; p.chestR = 18;
            p.fl = new V3(12, 5, 11); p.fr = new V3(12, -5, 11); p.hl = new V3(3, 7, 7); p.hr = new V3(3, -7, 7);
            p.headPitch = -0.7f; p.earBack = 0.8f; p.tuck = 1; p.tailBase = new V3(-13, 0, -4); p.tailUp = -1.2f; p.tailCurl = 0.62f;
        }
        else
        {
            // The larger black-cat torso needs room for a readable head,
            // bent forepaws and a tail curled close to the hindquarters.
            p.hip = new V3(-10, 0, 22); p.chest = new V3(5, 0, 24); p.head = new V3(18, 0, 32);
            p.hipR = 14; p.chestR = 12.5f;
            p.fl = new V3(20, 8, 12); p.fr = new V3(19, -8, 14);
            p.hl = new V3(1, 9, 8); p.hr = new V3(-2, -9, 7);
            p.headPitch = -.17f; p.headYaw = -.26f * cos(heading);
            p.earBack = .57f; p.tuck = .75f;
            p.tailBase = new V3(-11, 0, 3); p.tailUp = -.52f; p.tailCurl = .59f;
        }
        p.tailWave = 0; p.rollY = rollAngle;
    }

    // Keep the other feet cycling through a moving tap. The tapping
    // paw, chest and head still follow the click animation.
    void continueStride(ref Pose p)
    {
        var stride = Pose.Rest;
        run(ref stride);
        float w = tapStride;
        p.hip = V3.Mix(p.hip, stride.hip, w);
        p.hl = V3.Mix(p.hl, stride.hl, w);
        p.hr = V3.Mix(p.hr, stride.hr, w);
        // Shorter steps keep the support paw behind the striking paw.
        if (act == Act.leftPaw || t >= .30f) p.fr = V3.Mix(p.fr, stride.fr, .64f * w);
        if (act == Act.rightPaw || t >= .30f) p.fl = V3.Mix(p.fl, stride.fl, .64f * w);
        p.tailUp += (stride.tailUp - p.tailUp) * w;
    }

    void walk(ref Pose p) {
        float a = 11, w = phase * 2 * PI;
        // Carry the head forward and closer to shoulder height during a stride.
        if (Style.OnlyBlackCat) { p.head.x += 3; p.head.z -= 5; p.headPitch = .10f; }
        p.fl += foot(phase, a, 8); p.hr += foot(phase + 0.08f, a, 7); p.fr += foot(phase + 0.5f, a, 8); p.hl += foot(phase + 0.58f, a, 7);
        float bob = sin(w * 2) * 1.6f;
        p.hip.z += bob; p.chest.z -= bob * 0.6f; p.head.z -= bob * 0.5f; p.head.x += sin(w * 2 + 0.6f) * 0.9f;
        p.hip.y = sin(w) * 1.2f; p.chest.y = -sin(w) * 1;
        p.tailUp = 0.95f + sin(w * 2) * 0.07f; p.tailSide = sin(w) * 0.32f; p.tailCurl = 0.15f; p.tailWave = 0.14f; p.squash = sin(w * 2 + 0.5f) * 0.022f; p.headRoll = sin(w) * 0.045f;
    }
    void run(ref Pose p) {
        float w = phase * 2 * PI, s = sin(w), c = cos(w);
        p.hip = new V3(-18 - s * 4, 0, 29 + c * 4); p.chest = new V3(12 + s * 4, 0, 30 - c * 3); p.head = new V3(27 + s * 3, 0, 50 - c * 2.5f);
        p.lift = max(0, s) * 7;
        p.fl = new V3(14 + s * 20, 6, 5 + max(0, c) * 9); p.fr = new V3(14 + sin(w - 0.5f) * 20, -6, 5 + max(0, cos(w - 0.5f)) * 9);
        p.hl = new V3(-17 - s * 19, 6.5f, 5 + max(0, -c) * 7); p.hr = new V3(-17 - sin(w - 0.4f) * 19, -6.5f, 5 + max(0, -cos(w - 0.4f)) * 7);
        p.squash = s * 0.05f; p.tailUp = 0.6f + c * 0.2f; p.tailCurl = 0.07f + s * 0.05f; p.tailWave = 0.16f; p.earBack = 0.35f; p.hipR = 13.5f; p.chestR = 12.5f;
    }
    void sit(ref Pose p) {
        float b = sin(time * 2.1f);
        p.hip = new V3(-8, 0, 17); p.chest = new V3(4, 0, 38 + b * 0.5f); p.head = new V3(9, 0, 63 + b * 0.8f); p.hipR = 18.5f + b * 0.2f; p.chestR = 14.5f;
        p.fl = new V3(12, 5, 5); p.fr = new V3(12, -5, 5); p.hl = new V3(5, 11, 5); p.hr = new V3(5, -11, 5);
        if (Style.OnlyBlackCat) {
            p.hip.z = 22; p.chest.x = 7; p.head.x = 13; p.headPitch = .415f;
            p.fl = new V3(19, 8.4f, 5); p.fr = new V3(19, -8.4f, 5);
        }
        p.tailBase = new V3(-13, 0, -10); p.tailUp = -0.1f; p.tailCurl = 0.07f + max(0, sin(time * 1.3f)) * 0.09f;
        p.tailSide = 0.85f + sin(time * 0.9f) * 0.12f; p.tailSideCurl = 0.25f + sin(time * 0.9f - 0.8f) * 0.07f; p.tailWave = 0;
    }
    void loaf(ref Pose p) {
        float b = sin(time * 1.6f);
        p.hip = new V3(-12, 0, 15 + b * 0.5f); p.chest = new V3(6, 0, 14); p.head = new V3(17, 3, 20 + b * 0.5f); p.hipR = 16 + b * 0.5f; p.chestR = 14;
        p.fl = new V3(14, 7, 5); p.fr = new V3(14, -7, 5); p.hl = new V3(-6, 11, 5); p.hr = new V3(-6, -11, 5);
        p.headPitch = 0.1f; p.headRoll = 0.13f; p.tailBase = new V3(-13, 0, -9); p.tailUp = 0; p.tailCurl = 0; p.tailSide = 1; p.tailSideCurl = 0.42f; p.tailWave = 0;
    }
    void bow(ref Pose p) {
        p.hip = new V3(-14, 0, 37); p.chest = new V3(15, 0, 19); p.head = new V3(24, 0, 34); p.headPitch = 0.2f;
        p.fl = new V3(35, 6, 5); p.fr = new V3(35, -6, 5); p.tailUp = 1.2f; p.tailCurl = 0.1f;
    }
}
