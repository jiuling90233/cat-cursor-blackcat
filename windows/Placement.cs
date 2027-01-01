using System;
using static M;

// Logical desktop coordinates, +Y up. An uninitialised area has no edges
// (exports, the settings preview and scripted input use their own space).
readonly struct ScreenArea
{
    readonly double left, right, bottom, top;
    readonly bool bounded;

    public ScreenArea(double left, double bottom, double right, double top)
    {
        this.left = left; this.bottom = bottom; this.right = right; this.top = top;
        bounded = right > left && top > bottom;
    }

    // Limit the feet, not the window. Let the ears and tail cross the edge.
    // A fixed inset avoids making the whole cat bob with the breathing pose.
    public P2 Fit(P2 feet, double scale)
    {
        if (!bounded) return feet;
        double side = Math.Min(22 * scale, (right - left) * .5);
        feet.x = Math.Max(left + side, Math.Min(right - side, feet.x));
        feet.y = Math.Max(bottom, Math.Min(top - 78 * scale, feet.y));
        return feet;
    }
}

// Screen-space placement for a paw that cannot reach along the floor.
// The final wrist uses the animated shoulder in Rig, not this estimate.
static class PawPlacement
{
    public static P2 WithinReach(P2 feet, P2 pointer, float heading, double scale, float blend = 1)
    {
        // Project the average of the two shoulder positions in a lowered
        // tapping pose, including the offset from the wrist to the toes.
        var centre = Rig.ProjectGround(25 * cos(heading), 25 * sin(heading));
        double dx = pointer.x - centre.x * scale - feet.x;
        double dy = pointer.y - (centre.y + 19) * scale - feet.y;
        double distance = hypot(dx, dy);
        // A normal stance projects up to 35 units away. Bring the limit
        // in gradually, leaving room for shoulder separation and stride.
        double radius = (35 - 4 * blend) * scale;
        if (distance > radius)
        {
            double move = 1 - radius / distance;
            feet.x += dx * move;
            feet.y += dy * move;
        }
        return feet;
    }
}
