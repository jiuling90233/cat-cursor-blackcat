using System;
using System.Collections.Generic;
using System.Linq;
using static M;

struct P2
{
    public double x, y;
    public P2(double x, double y) { this.x = x; this.y = y; }
    public static P2 operator *(P2 p, double scale) => new P2(p.x * scale, p.y * scale);
}

/// One frame of mouse state. The live app reads it from Windows; the self-test feeds a script. y points up.
struct MouseSample
{
    public P2 p;
    public bool left, right, other;                     // currently held
    public int leftClicks, rightClicks, otherClicks;    // new presses since last frame
    public double scroll;                              // +6 for an upward detent, -6 for a downward one
    public bool scrollMixed;                           // both vertical directions in a single frame
    public float? volume;                               // set when the volume just changed
    public bool busy, small, typed;

    // Edges can arrive after a short tap has already been released. Never
    // synthesize a second sound when we fall back to a still-held button.
    public Act? press => leftClicks > 0 ? Act.leftPaw : rightClicks > 0 ? Act.rightPaw :
        otherClicks > 0 ? Act.bothPaws : (Act?)null;
    public bool button => left || right || other || press.HasValue;
    public bool direct => button || scroll != 0 || volume.HasValue;
    public bool Holds(Act a) => a == Act.leftPaw ? left : a == Act.rightPaw ? right : a == Act.bothPaws && other;
}

/// Button ownership persists between frames, independently of the tap animation.
sealed class ButtonMotion
{
    P2? down;
    bool dragging;
    double fastTravel;
    public bool KeepSide { get; private set; }

    public void Reset() { down = null; dragging = KeepSide = false; fastTravel = 0; }
    public void Rescale(double ratio) { down *= ratio; fastTravel *= ratio; }

    public Act? Step(MouseSample m, Act current, bool precise, double moved, double dt, double scale)
    {
        if (!m.left) Reset();
        else if (m.leftClicks > 0 || !down.HasValue)
        {
            // A release and re-press can both happen between display frames.
            down = m.p;
            dragging = false;
            KeepSide = precise;
            fastTravel = 0;
        }
        else
        {
            if (hypot(m.p.x - down.Value.x, m.p.y - down.Value.y) > 6) dragging = true;
            // A slow selection can reverse many times. Unlock only once
            // on a sustained sweep, without delaying the actual drag.
            if (KeepSide)
            {
                fastTravel = Math.Max(0, fastTravel + moved - 220 * dt);
                if (fastTravel > Math.Max(24, 32 * scale)) KeepSide = false;
            }
        }

        if (dragging) return Act.drag;
        if (m.press.HasValue) return m.press;
        if (m.Holds(current)) return current;
        if (m.left) return Act.leftPaw;
        if (m.right) return Act.rightPaw;
        if (m.other) return Act.bothPaws;
        return null;
    }
}

/// One stroke for an isolated detent. Keep at most the latest request while
/// a paw is on the page, so a fast wheel cannot build a queue of animations.
sealed class WheelMotion
{
    int direction, pending;
    double phase, rate, quiet, lead;
    public bool active => direction != 0;
    public Act action => direction > 0 ? Act.pushUp : Act.pushDown;
    public float stroke => (float)phase;

    public void Reset()
    {
        direction = pending = 0; phase = rate = quiet = lead = 0;
    }

    public void Step(double dt, MouseSample m, bool blocked, double turnTime = 0)
    {
        if (blocked) { Reset(); return; }
        // Windows sends a positive delta on upward scroll, which moves
        // the contents of the document down. No mouse input is synthesized.
        int request = -Math.Sign(m.scroll);
        if (!active && request == 0) return;
        rate = rate * Math.Exp(-5 * dt) + Math.Abs(m.scroll) / 6 * 5;
        if (request != 0)
        {
            if (!active) lead = turnTime;
            if (!active || phase < .14) { direction = request; pending = 0; }
            else pending = request;
        }
        quiet = request == 0 ? quiet + dt : 0;
        // Finish the current stroke after release, without replaying stale ticks.
        if (pending == direction && quiet > .15) pending = 0;
        double pivot = Math.Min(dt, lead); lead -= pivot;
        double previous = phase;
        phase += (dt - pivot) * (1.82 + Math.Min(.74, .036 * rate));
        // The end of a slide is the start of the opposite slide.
        // Reverse in contact, without pulling the hand back to the chest.
        if (pending != 0 && pending != direction && phase >= .74 && previous < .82)
        {
            direction = pending; pending = 0; phase -= .48;
        }
        if (phase < 1) return;
        if (pending == 0) { Reset(); return; }
        phase -= 1;
        direction = pending; pending = 0;
    }
}

/// Decides what the cat does and where it stands. Position is the cat's feet.
sealed class Follower
{
    public readonly Animator anim = new Animator();
    public P2 pos = new P2(400, 400);
    public ScreenArea screen;
    P2? stance, dragGoal;   // relaxed offset in rig units, last drag target in desktop units
    float stanceHeading;
    public double size = 1;             // points per rig unit
    public bool allowSleep = true;
    public Plaything toy = Plaything.none;      // what it plays with when nothing happens
    public double calm; double playFrom = 12, playFor = 15;   // calm: no mouse and no keyboard
    public double shrink = 1, idle, gap;
    public Act? cue;                    // set for the one frame where a move with a sound begins
    P2? last, trail;                   // trail: dragged behind the pointer like a leash, so the cat faces where it is going
    P2? watchFrom;                    // where the pointer settled, before small glances
    P2? watchedHead;                   // frozen projection relative to the pointer anchor, in rig units
    double watchPeak;                  // how far above the anchor this glance has reached
    const double HeadPassHeight = 24, TravelEpsilon = 1e-6;
    bool overHead => watchPeak > HeadPassHeight;
    readonly ButtonMotion buttons = new ButtonMotion();
    readonly WheelMotion wheel = new WheelMotion();
    P2 travel, wheelOrigin, petCenter;
    double resumeWheelAt, wheelSince, alignUntil;
    double velocity, runX, runStart, clock, shakeReady, purrReady, nextStretch = 14;
    float wanted = -2.3f;
    float? verticalAimX;
    readonly List<(double at, double speed, double length, P2 end)> reversals = new List<(double, double, double, P2)>();
    const float Reach = 52;
    const double TapRange = 125;
    const double JumpDistance = 142;
    public bool Entering { get; private set; }
    P2 entryHome, returnOffset;
    double takeoffOffset;
    float returnHeading;
    bool remembered;
    public float facing => Entering ? returnHeading : anim.heading;

    // Petting is a deliberate, local series of strokes. Never buffer strokes
    // through scrolling, clicks, other animations, or the gesture cooldown.
    Act? Gesture(P2 from, double dx, double dt, bool free)
    {
        if (!free || clock < shakeReady)
        {
            runX = 0; reversals.Clear(); return null;
        }
        if (dx == 0) return null;
        bool turned = dx * runX < 0;
        if (!turned)
        {
            if (runX == 0) runStart = clock - dt;
            runX += dx;
            return null;
        }
        double distance = Math.Abs(runX), duration = clock - runStart;
        runX = dx; runStart = clock;
        if (distance <= 14 || duration >= .6) return null;
        reversals.RemoveAll(r => clock - r.at > 1.3);
        reversals.Add((clock, distance / Math.Max(.01, duration), distance, from));
        if (reversals.Count < 5) return null;
        bool hard = reversals.Average(r => r.speed) > 1100;
        if (!hard)
        {
            if (clock < purrReady || reversals.Count < 7) return null;
            double left = from.x, right = from.x, low = from.y, high = from.y;
            for (int i = reversals.Count - 7; i < reversals.Count; i++)
            {
                var stroke = reversals[i];
                if (stroke.length < 22 || stroke.length > 110) return null;
                left = Math.Min(left, stroke.end.x); right = Math.Max(right, stroke.end.x);
                low = Math.Min(low, stroke.end.y); high = Math.Max(high, stroke.end.y);
            }
            if (right - left > 120 || high - low > 72) return null;
            petCenter = new P2((left + right) * .5, (low + high) * .5);
            anim.petSide = from.x < petCenter.x ? -1 : 1;
            purrReady = clock + 12;
        }
        shakeReady = clock + 3;
        reversals.Clear(); runX = 0;
        return hard ? Act.fall : Act.purr;
    }

    // At rest the pointer can come closer without sending the cat around
    // to its other side. Vertical reach is shorter in the projected view.
    double InwardAllowance(double x, double y, double distance, double scale)
    {
        double forwardX = cos(anim.heading), forwardY = sin(anim.heading);
        double back = -(x * forwardX + y * forwardY) / distance;
        if (back <= 0) return 0;
        return 24 * scale * (.42 + .58 * Math.Abs(forwardX)) * back * back;
    }

    bool WithinReach(P2 pointer, P2 anchor, double scale)
    {
        double x = pointer.x - anchor.x, y = pointer.y - anchor.y, d = hypot(x, y);
        double radius = Math.Max(7, 12 * scale);
        return d <= radius || d <= radius + InwardAllowance(x, y, d, scale);
    }

    // A pointer moving up to the face then down over the chest is still
    // local. Keep the previous foothold until it clears the cat's outline.
    bool OverCat(P2 pointer, P2 origin, double k)
    {
        double x = (pointer.x - origin.x) / k, y = (pointer.y - origin.y) / k;
        const double pastPaws = 30, margin = 16;
        if (y < -pastPaws - 1e-6 || y > 142 || (!overHead && y <= 0)) return false;
        // Sitting, breathing and looking down must not push a stationary
        // pointer out of a region that it entered a few frames earlier.
        if (!watchedHead.HasValue)
        {
            var head = Rig.HeadOffset(anim);
            watchedHead = new P2(head.x + (pos.x - origin.x) / k, head.y + (pos.y - origin.y) / k);
        }
        double hx = watchedHead.Value.x, hy = watchedHead.Value.y;
        if (x < Math.Min(0, hx) - margin || x > Math.Max(0, hx) + margin) return false;
        // Above shoulder level, allow both the approach from the dot
        // and a vertical pass from the cheek. Leave room for side travel.
        if (y > 66)
        {
            double centre = hx * Math.Min(1, y / Math.Max(20, hy));
            if (y > hy + 18 || Math.Min(Math.Abs(x - centre), Math.Abs(x - hx)) > 15) return false;
        }
        return overHead || Math.Abs(x) <= Math.Max(10, y * (Math.Abs(hx) + margin) / Math.Max(20, hy));
    }

    // A press or departure can end a glance in this frame. Keep the hit
    // test and trail decision together, before clearing its anchor.
    struct PointerPath
    {
        public bool nearby, onCat, headContact;
        public P2? restartFrom;
        public double advance;
    }

    PointerPath WatchPointer(MouseSample m, P2 from, double moved, double wasIdle, double k, bool free)
    {
        var origin = watchFrom ?? (anim.atPage ? wheelOrigin : from);
        bool wasOverHead = overHead;
        bool settled = watchFrom.HasValue || anim.atPage || wasIdle > .3;
        // A quick down-up stroke may return to the head before the feet
        // have stopped. Only arm this shortcut against downward pursuit.
        bool backUp = sin(anim.heading) < -.86f && trail is P2 tail &&
            tail.y - from.y > 8 * k && m.p.y - from.y > 1.5 * Math.Abs(m.p.x - from.x);
        bool onCat = free && !wheel.active && (settled || wasIdle > .04 || backUp) && OverCat(m.p, origin, k);
        bool nearby = onCat || ((settled || anim.tapping) && WithinReach(m.p, origin, k));
        double x = m.p.x - origin.x, y = m.p.y - origin.y;
        // Below the paws, restart at the last pointer position. When
        // leaving above the head, resume from the original anchor.
        bool leavingHead = wasOverHead && !onCat && moved > TravelEpsilon && !m.direct;
        bool crossed = leavingHead && m.p.y < origin.y;
        var path = new PointerPath {
            nearby = nearby, onCat = onCat,
            headContact = onCat && (wasOverHead || y > HeadPassHeight * k),
            restartFrom = crossed ? from : (P2?)null,
            advance = leavingHead && !crossed ? hypot(x, y) : moved
        };
        bool passive = !m.direct && !m.busy && !m.small && !m.scrollMixed;
        if (!onCat || !passive) watchedHead = null;
        watchPeak = watchedHead.HasValue ? Math.Max(watchPeak, y / k) : 0;

        anim.glance = default; anim.lookDown = 0;
        bool resting = anim.act == Act.idle || anim.act == Act.sit;
        if (!passive || anim.atPage || !nearby || (!onCat && !resting))
        {
            watchFrom = null;
            return path;
        }
        watchFrom = origin;
        if (onCat) wanted = anim.heading;
        Glance(x, y, k);
        return path;
    }

    // Keep the eyes relative to one fixed point so even very slow
    // deliberate travel eventually leaves the resting area.
    void Glance(double x, double y, double k)
    {
        double radius = Math.Max(Math.Max(6, 8 * k), hypot(x, y));
        anim.glance = new V2((float)(x / radius), (float)(y / radius));
        // In profile an inward glance is almost invisible. Dip the chin
        // only as the pointer approaches the toes, well past normal jitter.
        if (!overHead) anim.lookDown = smooth((float)((-x * cos(anim.heading) / k - 8) / 24));
        else
        {
            // Follow the descending pointer with the chin. Do not nod
            // on the way up or keep the chin down after the hand stops.
            double high = Math.Min(50, watchPeak);
            float dip = smooth((float)((high - y / k) / high)) * (1 - smooth((float)((idle - .35) / .45)));
            anim.glance.y -= (anim.glance.y + .7f) * dip;
            anim.lookDown = dip;
        }
    }

    public void step(double dt, MouseSample m)
    {
        clock += dt; cue = null;
        // Interrupt at the current position. Pursuit closes the gap and only
        // aligns the paw once the target is actually within reach.
        if (Entering && m.direct)
        {
            // If the input itself revealed the cat, takeoff has never been
            // drawn. Start at the stored anchor instead of sliding in sideways.
            if (anim.t == 0) pos = entryHome;
            CancelEntry();
        }
        if (Entering) { StepEntry(dt, m); return; }
        var from = last ?? m.p; last = m.p;
        double dx = m.p.x - from.x, moved = hypot(dx, m.p.y - from.y), wasIdle = idle;
        // A physical pixel can be half a logical pixel or less. Use the
        // settled radius for tremor, not a per-frame cutoff on slow travel.
        bool displaced = moved > TravelEpsilon;
        if (displaced || m.button ||
            (m.scroll != 0 && anim.act != Act.sleep)) idle = 0; else idle += dt;
        if (idle < wasIdle) nextStretch = random(12, 17);
        if (idle == 0 || m.typed) { if (calm > 0) { playFrom = random(11, 14); playFor = random(14, 20); } calm = 0; } else calm += dt;
        shrink += ((m.small ? 0.62 : 1) - shrink) * (1 - Math.Exp(-12 * dt));
        double k = size * shrink; var act = anim.act;

        bool free = act == Act.idle || act == Act.walk || act == Act.run || act == Act.sit;
        var path = WatchPointer(m, from, moved, wasIdle, k, free);
        bool precise = m.button && path.nearby;
        var button = buttons.Step(m, act, precise, moved, dt, k);
        // A press just as a pursuit ends must not spend the rest of a
        // pending turn while the paw is landing. Keep the current side.
        bool landing = button.HasValue && button != Act.drag && (m.press.HasValue || !anim.tapping) &&
            (precise || hypot(m.p.x - pos.x, m.p.y - pos.y) < TapRange * k);
        if (landing)
        {
            if (anim.atPage && !path.headContact) AimPagePress(m.p, k);
            else anim.heading = anim.bodyHeading;
            wanted = anim.heading;
            alignUntil = clock + .18;
        }
        if (act == Act.purr && (m.direct || m.busy || hypot(m.p.x - petCenter.x, m.p.y - petCenter.y) > 115))
        {
            // Intentional input takes priority over passive reactions.
            anim.play(Act.idle);
            act = anim.act;
        }
        var shake = Gesture(from, dx, dt, free && !m.direct && !m.scrollMixed && !m.busy && !wheel.active);

        double napTime = toy == Plaything.none ? 40 : 80;
        bool sleepy = idle > napTime && allowSleep;
        anim.drowsy = allowSleep ? clamp01((float)((idle - napTime + 4) / 4)) : 0;
        bool restingAtPage = TrackPage(m, from, dt, k, sleepy, path.onCat);
        bool nearPage = wheel.active || restingAtPage;
        bool steady = landing || buttons.KeepSide || (precise && button != Act.drag);
        bool locked = (act == Act.fall || act == Act.purr) && !anim.finished;
        Steer(m, dt, k, in path, nearPage, steady, locked);

        var focus = restingAtPage ? wheelOrigin : watchFrom ?? m.p;
        var goal = StandAt(focus, anim.heading, k);
        if (stance.HasValue && (abs(wrapAngle(anim.heading - stanceHeading)) > .01f ||
            (displaced && !m.button && !watchFrom.HasValue && !nearPage && !anim.tapping)))
            stance = null;
        if (stance is P2 offset)
        {
            goal.x += offset.x * k;
            goal.y += offset.y * k;
        }
        // A vertical turn can point sideways for a few frames. Keep the
        // chase on the pointer's line instead of orbiting it through 52 units.
        if (verticalAimX is float lateral) goal.x = focus.x - lateral * Reach * k;
        var inside = screen.Fit(goal, k);
        bool reaching = button.HasValue || (anim.tapping && anim.t < .30f);
        // Fade between the normal planted paw and a lifted reach during
        // a slow drag across the inset. Never switch depth in one frame.
        float reach = !reaching ? 0 : stance.HasValue ? 1 :
            smooth((float)(hypot(inside.x - goal.x, inside.y - goal.y) / (6 * k)));
        goal = reach > 0 ? PawPlacement.WithinReach(inside, focus, anim.heading, k, reach) : inside;
        // Once a slow drag has engaged, move with the hand. Damp only
        // the remaining error. Fast sweeps keep their normal pursuit lag.
        var before = pos;
        bool planted = act == Act.drag || (anim.tapping && anim.held && anim.t >= .14f);
        if (buttons.KeepSide && planted && dragGoal is P2 previous)
        {
            double slip = 1 - smooth((float)((moved - Math.Max(1, 220 * dt)) / Math.Max(1, 160 * dt)));
            pos.x += (goal.x - previous.x) * slip;
            pos.y += (goal.y - previous.y) * slip;
        }
        dragGoal = m.left && buttons.KeepSide ? goal : (P2?)null;
        double ex = goal.x - pos.x, ey = goal.y - pos.y, err = hypot(ex, ey);
        // Busy spinning or purring: stay put, but glide along if the pointer leaves.
        double pullIn = locked ? Math.Max(0, 1 - 90 / Math.Max(err, 1)) : 1;
        // Resolve any resting offset during the lift, before paw contact.
        bool align = clock < alignUntil && (button.HasValue || anim.tapping) && err < TapRange * k;
        Follow(ex, ey, err, pullIn, m.left || align, dt);
        double speed = hypot(pos.x - before.x, pos.y - before.y) / dt;
        // As in StepEntry, measure the distance at this frame's final position.
        gap = hypot(m.p.x - pos.x, m.p.y - pos.y);
        double unit = speed / k;        // rig units per second
        // Brace only for a fast stop. This affects the joints, not the chase
        // spring or the pointer position used to align a tap.
        anim.brake = displaced || m.direct ? 0 :
            smooth((float)((velocity - 175) / 170)) * smooth((float)((velocity - unit - 40) / 150));
        double push = (Math.Min(unit, 520) - velocity) * (1 - Math.Exp(-9 * dt)); velocity += push;
        anim.push = clamp((float)(push / dt) / 2200, -1, 1);

        bool moving = unit > 26 || err > 9 * k;
        ChooseAction(m, button, shake, moving, sleepy, unit, nearPage);
        anim.reachBlend = reach;
        anim.reachHeight = reach > 0 ? (float)((m.p.y - goal.y) / k) : 0;
        UpdatePose(m, dt, k, unit, goal);
    }

    // Only a settled page owns the anchor. A live stroke can still track
    // small wheel nudges, and a deliberate departure interrupts the stroke.
    bool TrackPage(MouseSample m, P2 from, double dt, double k, bool sleepy, bool onCat)
    {
        var act = anim.act;
        double pageRadius = Math.Max(6, 8 * k);
        bool pursuing = clock < resumeWheelAt;
        if (pursuing && hypot(m.p.x - wheelOrigin.x, m.p.y - wheelOrigin.y) > pageRadius)
        {
            wheelOrigin = m.p;
            resumeWheelAt = clock + .10;
        }
        bool blocked = pursuing || m.button || sleepy || act == Act.sleep || (act == Act.fall && !anim.finished);
        bool startingStroke = !blocked && !wheel.active && m.scroll != 0;
        if (startingStroke) { wheelOrigin = from; wheelSince = clock; }
        wheel.Step(dt, m, blocked, startingStroke ? Animator.PageTurnTime(anim.bodyHeading) : 0);
        // A finished stroke leaves the cat sitting at the page. Keep the
        // last wheel position fixed through release so a slow move can leave it.
        double pageDistance = hypot(m.p.x - wheelOrigin.x, m.p.y - wheelOrigin.y);
        // Lift the paw when the pointer leaves during a stroke. Require a
        // brief settling of the pointer before another detent can seat it.
        if (wheel.active && !startingStroke && pageDistance > 2 * pageRadius)
        {
            wheel.Reset();
            resumeWheelAt = clock + .10;
        }
        if (wheel.active && m.scroll != 0 && pageDistance > pageRadius && (startingStroke || clock - wheelSince >= .20))
        {
            wheelOrigin = m.p;
            wheelSince = clock;
        }
        return anim.atPage && !wheel.active && !m.button && !m.volume.HasValue &&
            clock >= resumeWheelAt && (onCat || WithinReach(m.p, wheelOrigin, k));
    }

    void Steer(MouseSample m, double dt, double k, in PointerPath path, bool nearPage, bool steady, bool locked)
    {
        if (path.restartFrom is P2 from)
        {
            trail = from;
            if (anim.atPage) wanted = anim.heading = anim.bodyHeading;
        }
        // Do not queue a turn under a petting hand or a slow selection.
        if (steady || anim.act == Act.purr || !trail.HasValue) trail = m.p;
        if (m.button || nearPage || locked) verticalAimX = null;
        // Leaving the page starts a fresh trail. Pre-scroll movement can
        // point in the opposite direction after a reading pause.
        bool leaving = anim.atPage && !nearPage && !m.button && !m.volume.HasValue && !path.restartFrom.HasValue;
        if (leaving || (path.advance > TravelEpsilon && !steady && !nearPage && !watchFrom.HasValue))
        {
            var tail = leaving ? wheelOrigin : trail.Value;
            double x = m.p.x - tail.x, y = m.p.y - tail.y, distance = hypot(x, y);
            double leash = 12 * k;
            double threshold = leaving ? 0 : leash;
            // The trail already lies behind the pointer. Half the resting
            // allowance stops a short correction during braking from
            // becoming a U-turn. A real departure still takes effect once.
            bool vertical = Math.Abs(x) < .40 * Math.Abs(y);
            if (!leaving && !m.button && distance > leash)
            {
                threshold += .5 * InwardAllowance(x, y, distance, k);
                if (vertical && sin(anim.heading) * Math.Sign(y) < -.86f)
                    threshold = Math.Max(threshold, 51 * k);
            }
            if (distance > threshold + 1e-6)
            {
                double r = Math.Min(1, Math.Max(threshold, leash) / distance);
                trail = new P2(m.p.x - x * r, m.p.y - y * r);
                float direction = (float)Math.Atan2(y / .62, x);
                verticalAimX = vertical && !m.button && !locked && (verticalAimX.HasValue || abs(cos(anim.heading)) < .50f)
                    ? cos(direction) : (float?)null;
                if (leaving || m.button) wanted = direction;
                else
                {
                    // Spend only the actual distance travelled on a turn.
                    // The last few pixels of a correction cannot ask the cat
                    // to finish a whole U-turn once the pointer has stopped.
                    float budget = (float)(Math.Min(path.advance, distance - threshold) / k) * .051f;
                    float pending = wrapAngle(wanted - anim.heading);
                    float desired = wrapAngle(direction - anim.heading);
                    if (pending * desired > 0) budget += abs(pending);
                    wanted = wrapAngle(anim.heading + clamp(desired, -budget, budget));
                }
            }
        }
        // Finish the last turn even after the pointer stops. Idle time
        // changes the resting pose, never the direction of travel.
        if (!locked)
        {
            float now = Animator.TurnStep(anim.heading, wanted, dt);
            anim.heading = wrapAngle(anim.heading + now);
            anim.turnRate += (now / (float)dt - anim.turnRate) * (float)(1 - Math.Exp(-20 * dt));
        }
        else anim.turnRate = 0;
    }

    void UpdatePose(MouseSample m, double dt, double k, double unit, P2 goal)
    {
        anim.held = m.Holds(anim.act);
        anim.tapStride = anim.tapping ? smooth((float)((unit - 35) / 240)) : 0;
        if (anim.act == Act.drag) anim.dragStride = smooth((float)((unit - 8) / 125));
        bool running = anim.act == Act.run || (anim.tapping && unit > 240);
        anim.gait = running ? clamp((float)(unit / 120), 2, 3.9f) : clamp((float)(unit / 55), 1.1f, 2.6f);
        anim.step((float)dt, wheel.active ? wheel.stroke : (float?)null, wanted);
        // Pin a landed paw, or the midpoint of the two paws holding a drag.
        bool contact = anim.tapping ? anim.t >= .07f && anim.t <= .30f :
            anim.act == Act.drag && (anim.carryGrip || anim.t >= .06f);
        bool near = contact && hypot(goal.x - pos.x, goal.y - pos.y) < 45 * k;
        anim.pawContact = near ? new V2(Rig.OriginX + (float)((m.p.x - pos.x) / k),
                                       Rig.OriginY + (float)((m.p.y - pos.y) / k)) : (V2?)null;
    }

    // Resolve input before letting a timed reaction finish. A released tap,
    // yawn or volume reaction must not swallow the next wheel detent.
    void ChooseAction(MouseSample m, Act? button, Act? shake, bool moving, bool sleepy, double unit, bool nearPage)
    {
        var act = anim.act;
        double distance = gap / (size * shrink);
        void Hit(Act a) { anim.play(a, true); cue = a; }
        void Rest(Act a) => anim.play(a, stayAtPage: nearPage);
        if (button is Act paw)
        {
            if (paw == m.press) Hit(paw);
            else anim.play(paw);
        }
        else if (wheel.active) anim.play(wheel.action);
        else if (shake is Act s)
        {
            if (s == Act.fall) { anim.heading = cos(anim.heading) <= 0 ? -2.75f : -0.4f; wanted = anim.heading; }
            if (s == Act.purr) wanted = anim.heading;
            Hit(s);
        }
        else if (m.volume is float v)
        {
            anim.loudness = v; bool again = act == Act.meow; Hit(Act.meow);
            if (again) anim.step(0.13f);        // already talking: skip the pop-in
        }
        else if (act.Duration() != null && !anim.finished && !(moving && (act == Act.stretch || act == Act.wake) && distance > 70)) return;
        else if (moving && !nearPage)
        {
            if (act == Act.sleep && anim.t > 3 && distance < 90) anim.play(Act.wake);
            else anim.play(unit > (act == Act.run ? 190 : 260) ? Act.run : Act.walk);
        }
        else if (m.busy) Rest(Act.loading);
        else if (act == Act.sleep && idle < 0.1) anim.play(Act.wake);
        else if (sleepy) Rest(Act.sleep);
        else if (anim.drowsy > 0) Rest(Act.sit);
        else if (toy != Plaything.none && calm > playFrom)
        {
            anim.toys = toy;
            if (calm < playFrom + playFor) Rest(Act.play); else { playFrom = calm + random(8, 14); playFor = random(14, 20); Rest(Act.sit); }
        }
        else if (idle > nextStretch && (!nearPage || idle > 55))
        {
            nextStretch = idle + (nearPage ? random(60, 90) : random(14, 24));
            anim.play(Act.stretch, true, stayAtPage: nearPage);
        }
        else if (nearPage || idle > 6 || (act == Act.sit && watchFrom.HasValue)) Rest(Act.sit);
        else anim.play(Act.idle);
    }

    // Exact critically damped response to a fixed target over one frame.
    // Limiting extension bounds acceleration on large pointer jumps.
    // Keep velocity across frames so direction changes have momentum.
    void Follow(double dx, double dy, double distance, double pull, bool dragging, double dt)
    {
        double omega = dragging ? 36 : 19, topSpeed = dragging ? 4200 : 3200;
        // At cruise, omega^2 * extension balances 2 * omega * speed.
        double maxExtension = 2 * topSpeed / omega;
        // Within reach the closed form is exact. When capped, re-evaluate
        // the effective target in small steps instead of discarding time.
        double elapsed = Math.Min(dt, .05); // same stall limit as the render loop
        int steps = pull * distance > maxExtension ? (int)Math.Ceiling(elapsed * 240) : 1;
        double h = elapsed / steps, u = omega * h, decay = Math.Exp(-u);
        double spring = 1 - (1 + u) * decay, coast = h * decay;
        for (int i = 0; i < steps; i++)
        {
            double gain = Math.Min(pull, maxExtension / Math.Max(.001, distance));
            double sx = dx * gain * spring + travel.x * coast, sy = dy * gain * spring + travel.y * coast;
            pos.x += sx; pos.y += sy;
            travel.x = (travel.x * (1 - u) + dx * gain * omega * u) * decay;
            travel.y = (travel.y * (1 - u) + dy * gain * omega * u) * decay;
            if (i + 1 < steps) { dx -= sx; dy -= sy; distance = hypot(dx, dy); }
        }
    }

    // The seated body can face almost opposite the old pursuit heading.
    // Pick a stance once during the lift. A bounded turn and a short step
    // share the correction, keeping the normal projected paw target.
    void AimPagePress(P2 pointer, double k)
    {
        const float limit = .40f * PI;
        float facing = anim.bodyHeading;
        if (abs(wrapAngle(anim.heading - facing)) <= limit) return;
        float best = facing;
        double cost = double.MaxValue;
        for (int i = -8; i <= 8; i++)
        {
            float turn = limit * i / 8;
            float angle = wrapAngle(facing + turn);
            var foot = screen.Fit(StandAt(pointer, angle, k), k);
            double dx = (foot.x - pos.x) / k, dy = (foot.y - pos.y) / k;
            double score = dx * dx + dy * dy + 100 * turn * turn;
            if (score < cost) { best = angle; cost = score; }
        }
        anim.heading = stanceHeading = best;
        // Allow a bent foreleg to take part of the reach. Keep the new
        // foothold after release until the next deliberate departure.
        var natural = StandAt(pointer, best, k);
        double x = (pos.x - natural.x) / k, y = (pos.y - natural.y) / k;
        double keep = Math.Min(1, 20 / Math.Max(.001, hypot(x, y)));
        var near = new P2(natural.x + x * k * keep, natural.y + y * k * keep);
        var placed = PawPlacement.WithinReach(near, pointer, best, k);
        stance = new P2((placed.x - natural.x) / k, (placed.y - natural.y) / k);
    }

    // pos is a ground point, not the tip of the pointer. Entry and
    // pursuit use the same anchor so the cat never slides after landing.
    static P2 StandAt(P2 pointer, float heading, double k)
    {
        var g = Rig.ProjectGround(cos(heading) * Reach, sin(heading) * Reach);
        // Ground() includes a one-unit vertical bias. Scale it with the
        // cat so a tiny or menu-sized cat has the same reachable target.
        return new P2(pointer.x - g.x * k, pointer.y + (1 - g.y) * k);
    }

    // Freeze the last visible heading and paw spacing before hidden input can
    // change either of them. Store relative coordinates for monitor changes.
    public void RememberSpot()
    {
        if (Entering) return;
        returnHeading = anim.heading;
        double k = size * shrink;
        var pointer = last ?? pos;
        var home = StandAt(pointer, returnHeading, k);
        // Never preserve tracking lag from a fast sweep as a resting offset.
        if (last.HasValue && hypot(pos.x - home.x, pos.y - home.y) < 2 * k) home = pos;
        returnOffset = new P2((home.x - pointer.x) / k, (home.y - pointer.y) / k);
        remembered = true;
    }

    P2 Landing(P2 pointer)
    {
        double k = size * shrink;
        return screen.Fit(new P2(pointer.x + returnOffset.x * k, pointer.y + returnOffset.y * k), k);
    }

    // Both kinds of return start with the same resting anchor. Hidden
    // pursuit, naps and old button state must not affect the first input.
    void PrepareReturn(P2 pointer)
    {
        if (!remembered) RememberSpot();
        entryHome = Landing(pointer);
        jump(entryHome);
        last = pointer; cue = null; idle = calm = 0;
        wanted = anim.heading = returnHeading; anim.turnRate = anim.push = 0;
        anim.pawContact = null; anim.held = false;
    }

    public void Reappear(P2 pointer)
    {
        PrepareReturn(pointer);
        anim.ResetToIdle();
    }

    public void Enter(P2 pointer, double left, double right)
    {
        PrepareReturn(pointer);
        double k = size * shrink;
        var home = entryHome;
        int side = cos(returnHeading) <= 0 ? -1 : 1;
        // Prefer the side the cat was facing. Shorten the leap at a screen
        // edge, switching sides only when there is no room to take off.
        double room = ((side < 0 ? home.x - left : right - home.x) / k) - 58;
        double opposite = ((side > 0 ? home.x - left : right - home.x) / k) - 58;
        if (room < 68 && opposite > room) { side = -side; room = opposite; }
        double distance = Math.Min(JumpDistance, Math.Max(45, room)) * k;
        takeoffOffset = side * distance;
        pos.x += takeoffOffset;
        anim.StartLeap(side); Entering = true;
    }

    public void CancelEntry()
    {
        if (!Entering) return;
        Entering = false; anim.play(Act.idle); anim.pawContact = null;
        anim.held = false; travel = default; velocity = 0;
    }

    void StepEntry(double dt, MouseSample m)
    {
        last = m.p; trail = m.p;
        anim.step((float)dt);
        // Follow the landing point with the same damping as walking.
        // A late mouse move cannot teleport the cat in the last frame.
        var land = Landing(m.p);
        pos = entryHome;
        double dx = land.x - pos.x, dy = land.y - pos.y;
        Follow(dx, dy, hypot(dx, dy), 1, false, dt);
        entryHome = pos;
        pos.x += takeoffOffset * (1 - anim.leapTravel);
        gap = hypot(m.p.x - pos.x, m.p.y - pos.y);
        if (anim.finished) { Entering = false; anim.play(Act.idle); }
    }

    // Screen positions are in logical pixels. Changing monitor DPI must not
    // create a mouse stroke or release a captured file drag.
    public void Rescale(double ratio)
    {
        pos *= ratio; last *= ratio; trail *= ratio; travel *= ratio; watchFrom *= ratio;
        wheelOrigin *= ratio; petCenter *= ratio; dragGoal *= ratio;
        if (Entering) { entryHome *= ratio; takeoffOffset *= ratio; }
        buttons.Rescale(ratio);
        reversals.Clear(); runX = 0;
    }

    public void jump(P2 p)
    {
        CancelEntry();
        if (anim.atPage) anim.ResetToIdle();
        pos = p; last = p; trail = watchFrom = null; travel = default; velocity = 0;
        watchedHead = null; watchPeak = 0; verticalAimX = null;
        stance = dragGoal = null; anim.reachBlend = anim.reachHeight = 0;
        anim.glance = default; anim.lookDown = anim.brake = anim.drowsy = 0;
        resumeWheelAt = alignUntil = 0;
        buttons.Reset(); wheel.Reset(); reversals.Clear(); runX = 0;
    }

    // Do not carry a partly completed drag, tap or swipe through a full-screen app.
    public void Suspend()
    {
        jump(pos);
        last = null;
        anim.play(Act.idle);
        cue = null; anim.held = false; anim.pawContact = null;
    }
}
