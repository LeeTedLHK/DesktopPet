using DesktopPet.Animations;
using DesktopPet.Services;

namespace DesktopPet.Tests;

public sealed class LifeRouteTests
{
    [Fact]
    public void AnApproachKeepsCursorClearAndLimitsTheDistance()
    {
        var area = new WorkArea(-1900, -30, 1900, 1040);
        var start = new PetPoint(-600, 80);
        var size = new PetSize(168, 168);
        var cursor = new PetPoint(-180, 164);
        var route = LifeRoute.Plan(start, cursor, size, area, true);
        Assert.False(route.Left);
        Assert.InRange(route.Target.X, start.X + 50, cursor.X - size.Width - 24);
        var far = LifeRoute.Plan(start, new(-1840, 164), size, area, false);
        Assert.True(far.Left);
        Assert.Equal(480, start.X - far.Target.X, 5);
        Assert.Equal(start, LifeRoute.Plan(start, new(-516, 164), size, area, true).Target);
        Assert.Equal(start, LifeRoute.Plan(start, null, size, area, true).Target);
    }

    [Fact]
    public void AlertRestAndSleepShareTheDescentButOnlySleepClosesTheEyes()
    {
        var poses = Enumerable.Range(0, 12).Select(i => new AnimationFrame($"{i}.png", i)).ToArray();
        var clip = BichonMotion.Apply(AnimationDefinition.CreateClip(AnimationKind.LieDown, poses));
        Assert.Equal(47, clip.Frames.Count);
        Assert.All(clip.Frames.Skip(9).Take(29), f => Assert.Equal(9, f.Index));
        var sleep = Assert.IsType<AnimationClip>(clip.SleepTransition);
        Assert.Equal(11, sleep.RestDepth);
        Assert.Equal(Enumerable.Range(0, 12).Concat(Enumerable.Range(0, 11).Reverse()),
            sleep.Frames.Select(f => f.Index));
    }

    [Theory]
    [InlineData(-800, false)]
    [InlineData(-1440, true)]
    [InlineData(-1900, true)]
    [InlineData(-168, false)]
    public void InvitationKeepsTheBallAndReturnsToTheExactSpot(double x, bool offeredLeft)
    {
        var area = new WorkArea(-1900, -300, 1900, 1040);
        var start = new PetPoint(x, -113);
        var size = new PetSize(168, 168);
        var ball = new PetPoint(x + (offeredLeft ? 10 : 126), 9);
        var left = FetchSequence.ThrowLeft(start, size, area, ball, 32);
        var fetch = new FetchSequence(ToyKind.Ball, start, size, area, left, 230, offeredBall: ball);
        Assert.Equal(start, fetch.PetPosition);
        Assert.Equal(ball, fetch.ToyPosition);
        fetch.Advance(.016);
        Assert.True(fetch.ToyPosition.Y < ball.Y);
        Assert.Equal(left, fetch.ToyPosition.X < ball.X);
        var distance = 0d;
        for (var i = 0; i < 900 && !fetch.IsComplete; i++)
        {
            fetch.Advance(1d / 60);
            Assert.Equal(start.Y, fetch.PetPosition.Y);
            if (fetch.Phase == FetchPhase.Chasing) Assert.Equal(left, fetch.FacingLeft);
            distance = Math.Max(distance, Math.Abs(fetch.PetPosition.X - start.X));
        }
        Assert.True(distance > 50);
        Assert.True(fetch.IsComplete);
        Assert.Equal(start, fetch.PetPosition);
    }

    [Theory]
    [InlineData(AnimationKind.Sit, 6, 5)]
    [InlineData(AnimationKind.LieDown, 12, 9)]
    public void DownAndBackPreservesEveryIntermediatePose(AnimationKind kind, int count, int depth)
    {
        var poses = Enumerable.Range(0, count).Select(i => new AnimationFrame($"{i}.png", i)).ToArray();
        var clip = BichonMotion.Apply(AnimationDefinition.CreateClip(kind, poses));
        var indices = clip.Frames.Select(f => f.Index).ToArray();
        Assert.Equal(depth, clip.RestDepth);
        Assert.Equal(indices.Reverse(), indices);
        Assert.Equal(0, indices[0]);
        Assert.Equal(depth, indices.Max());
        Assert.All(indices.Zip(indices.Skip(1)), pair => Assert.InRange(Math.Abs(pair.First - pair.Second), 0, 1));
        Assert.True(clip.MirrorWithFacing);
        Assert.Equal(AnimationPlayback.Once, clip.Playback);
    }
}
