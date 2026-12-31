using DesktopPet.Animations;
using DesktopPet.Services;

namespace DesktopPet.Tests;

public sealed class BichonMotionTests
{
    private static AnimationClip Clip(AnimationKind kind, int count)
    {
        var source = Enumerable.Range(0, count).Select(i => new AnimationFrame($"{i}.png", i)).ToArray();
        return AnimationDefinition.CreateClip(kind, source, walkFps: 10);
    }

    [Theory]
    [InlineData(AnimationKind.WalkLeft, AnimationKind.CarryLeft)]
    [InlineData(AnimationKind.WalkRight, AnimationKind.CarryRight)]
    public void OnlyWalkingSlowsDown(AnimationKind walk, AnimationKind carry)
    {
        var original = Clip(walk, 8);
        var updated = BichonMotion.Apply(original);
        Assert.Equal(8.5, updated.FramesPerSecond);
        Assert.Same(original.Frames, updated.Frames);
        Assert.Equal(.941176, 8 / updated.FramesPerSecond, 6);
        var returning = Clip(carry, 8);
        Assert.Same(returning, BichonMotion.Apply(returning));
        Assert.Equal(TimeSpan.FromMilliseconds(100), returning.FrameInterval);
        Assert.Equal(12, BichonMotion.Apply(Clip(AnimationKind.RunLeft, 8)).FramesPerSecond);
        Assert.Equal(8.5, WalkMotion.AnimationSeconds(45, 1, 1, updated.MaxWalkRate) * updated.FramesPerSecond, 6);
        Assert.Equal(8, WalkMotion.AnimationSeconds(60, .6, 1, updated.MaxWalkRate) * updated.FramesPerSecond, 6);
        Assert.Equal(0, WalkMotion.AnimationSeconds(0, .5, 1, updated.MaxWalkRate));
    }

    [Theory]
    [InlineData(AnimationKind.Stretching, 6, 3, "012332145")]
    [InlineData(AnimationKind.Feeding, 6, 1.5, "0123045")]
    [InlineData(AnimationKind.LookLeft, 3, 2, "01222210")]
    [InlineData(AnimationKind.LookRight, 3, 2, "01222210")]
    public void GesturesUseWholePosesAndKeepTheirDuration(AnimationKind kind, int count, double duration, string order)
    {
        var source = Clip(kind, count);
        var gesture = BichonMotion.Apply(source);
        Assert.Equal(order, string.Concat(gesture.Frames.Select(f => f.Index)));
        Assert.Equal(duration, gesture.Frames.Count / gesture.FramesPerSecond, 6);
        Assert.Equal(AnimationPlayback.Once, gesture.Playback);
        Assert.All(gesture.Frames, f => Assert.Same(source.Frames[f.Index], f));
    }

    [Fact]
    public void UnrelatedSkinsAndFallbacksKeepTheirOwnTiming()
    {
        var custom = Clip(AnimationKind.Stretching, 10);
        Assert.Same(custom, BichonMotion.Apply(custom));
        var fallback = AnimationDefinition.CreateClip(AnimationKind.Feeding, Clip(AnimationKind.Idle, 6).Frames, true);
        Assert.Same(fallback, BichonMotion.Apply(fallback));
        Assert.Equal(10, Clip(AnimationKind.WalkRight, 8).FramesPerSecond);
    }
}
