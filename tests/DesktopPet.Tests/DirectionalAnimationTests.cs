using DesktopPet.Animations;

namespace DesktopPet.Tests;

public sealed class DirectionalAnimationTests
{
    [Fact]
    public void OptionalRightIdleFallsBackToIdleAndNeverToWalk()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            foreach (var kind in new[] { "WalkRight", "Idle" })
                File.WriteAllText(Path.Combine(root.CreateSubdirectory(kind).FullName, kind + ".png"), "fixture");
            Assert.True(Enum.TryParse<AnimationKind>("IdleRight", out var right));
            var legacy = new AnimationLoader(root.FullName).Load()[right];
            Assert.True(legacy.IsFallback);
            Assert.Equal("Idle.png", Path.GetFileName(Assert.Single(legacy.Frames).Path));
            File.WriteAllText(Path.Combine(root.CreateSubdirectory("IdleRight").FullName, "right.png"), "fixture");
            var authored = new AnimationLoader(root.FullName).Load()[right];
            Assert.False(authored.IsFallback);
            Assert.Equal(AnimationPlayback.Loop, authored.Playback);
            Assert.Equal("right.png", Path.GetFileName(Assert.Single(authored.Frames).Path));
        }
        finally { root.Delete(true); }
    }

    [Theory]
    [InlineData(AnimationKind.TurnLeft, 8)]
    [InlineData(AnimationKind.TurnRight, 8)]
    [InlineData(AnimationKind.TurnRight, 4)]
    public void TurnFitsHalfASecondAtEitherDensity(AnimationKind kind, int count)
    {
        var frames = Enumerable.Range(0, count).Select(i => new AnimationFrame($"{i}.png", i)).ToArray();
        var clip = AnimationDefinition.CreateClip(kind, frames);
        Assert.Equal(AnimationPlayback.Once, clip.Playback);
        Assert.Equal(TimeSpan.FromMilliseconds(500), clip.FrameInterval * count);
    }
}
