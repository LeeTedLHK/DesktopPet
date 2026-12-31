namespace DesktopPet.Services;

public sealed class WalkMotion
{
    private PetPoint? _position;
    private double _speed;
    public double Distance { get; private set; }

    public static bool FaceLeft(double dx, double dy, bool facingLeft) =>
        Math.Abs(dx) <= Math.Max(2, Math.Abs(dy) * .12) ? facingLeft : dx < 0;

    public static PetPoint FollowTarget(PetPoint cursor, PetPoint position, PetSize size,
        WorkArea area, bool walking)
    {
        var dx = cursor.X - (position.X + size.Width / 2);
        var dy = cursor.Y - (position.Y + size.Height / 2);
        var distance = Math.Sqrt(dx * dx + dy * dy);
        var radius = Math.Sqrt(size.Width * size.Width + size.Height * size.Height) / 2 + 24;
        if (!double.IsFinite(distance) || distance <= radius) return position;

        var target = ScreenGeometry.Clamp(new(position.X + dx / distance * (distance - radius),
            position.Y + dy / distance * (distance - radius)), size, area);
        // Measure after clamping so a cursor beyond a screen edge cannot keep
        // retriggering the first step. Finish a step closer than we start one.
        var margin = walking ? 2d : 12d;
        var x = target.X - position.X;
        var y = target.Y - position.Y;
        return x * x + y * y <= margin * margin ? position : target;
    }

    public void Reset()
    {
        _position = null;
        _speed = Distance = 0;
    }

    public PetPoint Advance(PetPoint observed, PetPoint target, double cruiseSpeed, double seconds)
    {
        // Native window positions are rounded to pixels. Keep fractional travel
        // between ticks, but rebase if another action repositioned the window.
        var origin = _position ?? observed;
        if (Math.Abs(observed.X - origin.X) > 1 || Math.Abs(observed.Y - origin.Y) > 1)
        {
            origin = observed;
            _speed = 0;
        }
        var dx = target.X - origin.X;
        var dy = target.Y - origin.Y;
        var remaining = Math.Sqrt(dx * dx + dy * dy);
        var acceleration = cruiseSpeed / .24;
        var braking = cruiseSpeed / .28;
        var nextSpeed = Math.Min(cruiseSpeed, _speed + acceleration * seconds);
        // Cap this tick so there is still room to brake after it.
        var halfStep = braking * seconds / 2;
        var available = Math.Max(0, remaining - _speed * seconds / 2);
        var safeSpeed = Math.Sqrt(halfStep * halfStep + 2 * braking * available) - halfStep;
        nextSpeed = Math.Min(nextSpeed, safeSpeed);
        Distance = Math.Min(remaining, (_speed + nextSpeed) * .5 * seconds);
        if (remaining - Distance < .01)
        {
            Distance = remaining;
            _speed = 0;
            _position = target;
            return target;
        }
        _speed = nextSpeed;
        var next = new PetPoint(origin.X + dx * Distance / remaining, origin.Y + dy * Distance / remaining);
        _position = next;
        return next;
    }

    // At normal speed use the skin's cadence. Limit only how fast the paws
    // cycle at high travel speeds, without changing the desktop trajectory.
    public static double AnimationSeconds(double distance, double seconds, double scale, double maxRate) =>
        Math.Min(distance / (45 * scale), maxRate * seconds);
}
