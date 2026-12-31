namespace DesktopPet.Services;

/// <summary>A short visit targets a single safe spot. It never chases a moving pointer.</summary>
public readonly record struct LifeRoute(PetPoint Target, bool Left)
{
    public static LifeRoute Plan(PetPoint start, PetPoint? cursor, PetSize size,
        WorkArea area, bool facingLeft)
    {
        var center = start.X + size.Width / 2;
        if (cursor is not { } aim) return new(start, facingLeft);
        var spot = WalkMotion.FollowTarget(aim, start, size, area, false);
        var dx = spot.X - start.X;
        var dy = spot.Y - start.Y;
        var distance = Math.Sqrt(dx * dx + dy * dy);
        // A spontaneous visit must not cross an entire ultrawide desktop.
        if (distance > 480)
            spot = new(start.X + dx * 480 / distance, start.Y + dy * 480 / distance);
        return new(spot, WalkMotion.FaceLeft(aim.X - center, aim.Y - start.Y - size.Height / 2, facingLeft));
    }
}
