using DesktopPet.Animations;
using DesktopPet.Services;

namespace DesktopPet.Tests;

public sealed class WalkMotionTests
{
    [Theory]
    [InlineData(-3, 120, false, false)]
    [InlineData(3, 120, true, true)]
    [InlineData(1, 0, true, true)]
    [InlineData(-1, 0, false, false)]
    [InlineData(-30, 100, false, true)]
    [InlineData(30, 100, true, false)]
    [InlineData(5, 0, true, false)]
    public void AVerticalDestinationDoesNotFlipTheDogForSmallSidewaysChanges(
        double dx, double dy, bool facingLeft, bool expectedLeft)
    {
        Assert.Equal(expectedLeft, WalkMotion.FaceLeft(dx, dy, facingLeft));
    }

    [Fact]
    public void CursorNoiseDoesNotRestartAStoppedDogButMovingDogsCanFinishTheirStep()
    {
        var position = new PetPoint(100, 100);
        var size = new PetSize(120, 160);
        var area = new WorkArea(0, 0, 800, 600);
        // Radius from the centre is 100 DIP plus a 24 DIP margin.
        var nearby = new PetPoint(291, 180);
        Assert.Equal(position, WalkMotion.FollowTarget(nearby, position, size, area, walking: false));
        Assert.Equal(new PetPoint(107, 100), WalkMotion.FollowTarget(nearby, position, size, area, walking: true));
        Assert.Equal(new PetPoint(120, 100), WalkMotion.FollowTarget(new(304, 180), position, size, area, walking: false));
        Assert.Equal(position, WalkMotion.FollowTarget(new(282, 180), position, size, area, walking: true));
        Assert.Equal(position, WalkMotion.FollowTarget(new(double.NaN, 0), position, size, area, walking: false));
    }

    [Theory]
    [InlineData(25, 1.0 / 60)]
    [InlineData(45, 1.0 / 30)]
    [InlineData(100, 0.05)]
    public void RampsUpAndBrakesWithoutRoundingAwaySubpixelSteps(double speed, double dt)
    {
        var motion = new WalkMotion();
        var position = new PetPoint(0, 0);
        var target = new PetPoint(120, 90);
        var speeds = new List<double>();
        for (var i = 0; i < 1000 && position != target; i++)
        {
            var observed = new PetPoint(Math.Round(position.X), Math.Round(position.Y));
            var next = motion.Advance(observed, target, speed, dt);
            Assert.InRange(next.X, position.X, target.X);
            Assert.InRange(next.Y, position.Y, target.Y);
            speeds.Add(motion.Distance / dt);
            position = next;
        }
        Assert.Equal(target, position);
        Assert.Equal(speed, speeds.Max(), 6);
        Assert.True(speeds[0] < speed * .25 && speeds[^2] < speed * .6);
        Assert.Equal(150d, speeds.Sum() * dt, 5);
    }

    [Fact]
    public void ResetAndExternalRepositionDoNotReuseOldMomentum()
    {
        var motion = new WalkMotion();
        var target = new PetPoint(200, 0);
        var here = new PetPoint(0, 0);
        for (var i = 0; i < 20; i++) here = motion.Advance(here, target, 45, .05);
        var moved = motion.Advance(new(300, 0), target, 45, .05);
        Assert.InRange(moved.X, 299, 300);
        motion.Reset();
        Assert.Equal(new PetPoint(25, 0), motion.Advance(new(25, 0), new(25, 0), 45, .05));
        Assert.Equal(0, motion.Distance);
        // A tenth of a DIP is below the position precision of the native window.
        var close = new PetPoint(25.1, 0);
        for (var i = 0; i < 3; i++) moved = motion.Advance(new(25, 0), close, 45, .05);
        Assert.Equal(close, moved);
    }

    [Fact]
    public void WalkClockTracksDistanceScaleAndMaximumCadence()
    {
        Assert.Equal(0, WalkMotion.AnimationSeconds(0, .1, 1, 1.8));
        Assert.Equal(.1, WalkMotion.AnimationSeconds(4.5, .1, 1, 1.8), 6);
        Assert.Equal(.05, WalkMotion.AnimationSeconds(4.5, .1, 2, 1.8), 6);
        Assert.True(WalkMotion.AnimationSeconds(7.5, .1, 1, 1.8) > .1);
        Assert.InRange(WalkMotion.AnimationSeconds(30, .1, 1, 1.8), .16, .2);
    }

    [Theory]
    [InlineData(true, AnimationKind.WalkRight, AnimationKind.TurnRight)]
    [InlineData(false, AnimationKind.WalkLeft, AnimationKind.TurnLeft)]
    [InlineData(true, AnimationKind.WalkLeft, AnimationKind.StartLeft)]
    [InlineData(false, AnimationKind.WalkRight, AnimationKind.StartRight)]
    public void WalkingFromIdlePivotsOnlyWhenChangingDirection(bool left, AnimationKind walk, AnimationKind expected)
    {
        Assert.Equal(expected, MovementTransitions.ForChange(AnimationKind.Idle, walk, left));
    }
}
