namespace DesktopPet.Animations;

/// <summary>Timing and orientation for the built-in set of full-body poses.</summary>
public static class BichonMotion
{
    public const string Profile = "bichon";

    public static AnimationClip Apply(AnimationClip source)
    {
        if (source.IsFallback) return source;
        var frames = source.Frames;
        switch (source.Kind)
        {
            case AnimationKind.WalkLeft or AnimationKind.WalkRight when frames.Count == 8:
                var fps = source.FramesPerSecond * .85;
                return new AnimationClip(source.Kind, frames, fps, source.Playback)
                {
                    // At brisk tracking speed, one gait cycle takes at least 0.60 s.
                    MaxWalkRate = frames.Count / (.60 * fps)
                };
            case AnimationKind.Sit when frames.Count == 6:
                return Rest(5, 18);
            case AnimationKind.LieDown when frames.Count == 12:
                // Pose 9 is alert on the belly. Only sleep lowers the chin and closes the eyes.
                return Rest(9, 29) with { SleepTransition = Rest(11, 1) };
            case AnimationKind.Wag when frames.Count == 3:
                return Sequence(1.45, 1, 2, 1, 0, 1, 2, 1, 0, 1, 2, 1, 0, 1);
            case AnimationKind.Tilt when frames.Count == 3:
                return Sequence(1.55, 0, 1, 2, 2, 2, 2, 2, 2, 2, 1, 0);
            case AnimationKind.Blink when frames.Count == 3:
                return Sequence(.36, 0, 1, 2, 1, 0);
            case AnimationKind.LookLeft or AnimationKind.LookRight when frames.Count == 3:
                // Follow the cursor once, hold the gaze, then ease back to neutral.
                return Sequence(2, 0, 1, 2, 2, 2, 2, 1, 0);
            case AnimationKind.Stretching when frames.Count == 6:
                return Sequence(3, 0, 1, 2, 3, 3, 2, 1, 4, 5);
            case AnimationKind.Feeding when frames.Count == 6:
                return Sequence(1.5, 0, 1, 2, 3, 0, 4, 5);
            case AnimationKind.Happy or AnimationKind.Petting or AnimationKind.Dragging or
                AnimationKind.Sleep or AnimationKind.Yawning:
                return source with { MirrorWithFacing = true };
            default:
                return source;
        }

        AnimationClip Rest(int last, int hold)
        {
            var enter = Enumerable.Range(0, last).ToArray();
            var order = enter.Concat(Enumerable.Repeat(last, hold)).Concat(enter.Reverse()).ToArray();
            return Sequence(order.Length / 8d, order) with { RestDepth = last };
        }

        // Preserve source indices so reusing a pose also reuses its mouth anchor.
        AnimationClip Sequence(double duration, params int[] order) =>
            new(source.Kind, order.Select(i => frames[i]).ToArray(), order.Length / duration,
                AnimationPlayback.Once) { MirrorWithFacing = true };
    }
}
