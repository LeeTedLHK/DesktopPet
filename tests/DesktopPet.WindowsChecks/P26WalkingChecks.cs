using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopPet.Animations;
using DesktopPet.Models;
using DesktopPet.Services;
using DesktopPet.Views;

internal static class P26WalkingChecks
{
    private static int GroundRow(AnimationFrame frame)
    {
        var image = new BitmapImage(new Uri(frame.Path));
        var bitmap = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var stride = bitmap.PixelWidth * 4;
        var data = new byte[bitmap.PixelHeight * stride];
        bitmap.CopyPixels(data, stride, 0);
        for (var i = data.Length - 1; i >= 3; i -= 4)
            if (data[i] >= 128) return i / stride;
        return -1;
    }

    public static void Run(PetWindow pet, Action<bool, string> check, Action<int> pump,
        Action<FrameworkElement, string> render, string evidence)
    {
        var assets = Path.Combine(AppContext.BaseDirectory, "Assets", "Pet");
        var clips = new AnimationLoader(assets).Load();
        string Folder() => Path.GetFileName(Path.GetDirectoryName(((BitmapImage)pet.CurrentFrame!).UriSource.LocalPath))!;
        void WaitFor(string folder) => WindowsWait.Until(() => Folder() == folder, pump, folder);
        void Capture(string label) => render((FrameworkElement)pet.FindName("PetSurface"),
            Path.Combine(evidence, $"p26-{label}.png"));

        var grounded = new[] { AnimationKind.Idle, AnimationKind.IdleRight, AnimationKind.StartLeft,
            AnimationKind.StartRight, AnimationKind.WalkLeft, AnimationKind.WalkRight,
            AnimationKind.TurnLeft, AnimationKind.TurnRight, AnimationKind.StopLeft, AnimationKind.StopRight };
        foreach (var kind in grounded)
            check(!clips[kind].IsFallback && clips[kind].Frames.All(frame => GroundRow(frame) == 227),
                $"{kind} keeps the default dog's paws on the same ground line");

        foreach (var (turn, walk) in new[] { (AnimationKind.TurnLeft, AnimationKind.WalkLeft),
                     (AnimationKind.TurnRight, AnimationKind.WalkRight) })
        {
            var frames = clips[turn].Frames;
            check(frames.Count == 8 && !File.ReadAllBytes(frames[^1].Path)
                .SequenceEqual(File.ReadAllBytes(clips[walk].Frames[0].Path)),
                $"{turn} has eight poses and a distinct handoff to the first step");
        }

        // Exercise the actual window, including the paused resting pose and an interrupted pivot.
        pet.UpdateAnimation(PetState.WalkingLeft, false);
        pet.UpdateAnimation(PetState.Paused, true);
        WaitFor("Idle");
        Capture("rest-left");
        pet.UpdateAnimation(PetState.WalkingRight, true);
        check(pet.IsTurningForWalk && Folder() == "TurnRight", "A rightward start from left idle pivots first");
        WindowsWait.Until(() => pet.CurrentMouthAnchor.X > .4, pump, "front-facing pivot");
        var anchor = pet.CurrentMouthAnchor;
        Capture("front");
        pet.UpdateAnimation(PetState.WalkingLeft, true);
        check(Folder() == "TurnLeft" && pet.CurrentMouthAnchor == anchor,
            "Reversing mid-turn preserves the pivot pose and mouth location");
        pet.UpdateAnimation(PetState.WalkingRight, true);
        WaitFor("WalkRight");
        var first = pet.CurrentFrame;
        pet.AdvanceWalk(0, .1);
        pump(160);
        check(ReferenceEquals(first, pet.CurrentFrame), "A stationary walk clock does not step in place");
        pet.AdvanceWalk(pet.Width - 8, .1);
        check(!ReferenceEquals(first, pet.CurrentFrame), "Real travel advances the walking pose");
        pet.UpdateAnimation(PetState.Paused, true);
        WaitFor("IdleRight");
        Capture("rest-right");
        pet.UpdateAnimation(PetState.Paused, false);
        pet.UpdateAnimation(PetState.Paused, true);
        check(Folder() == "IdleRight", "Right-facing idle survives hiding and resuming");
        pet.UpdateAnimation(PetState.WalkingRight, true);
        check(Folder() == "StartRight", "Continuing right uses the same-facing start");
        WaitFor("WalkRight");
        pet.UpdateAnimation(PetState.WalkingLeft, true);
        WaitFor("WalkLeft");
        pet.UpdateAnimation(PetState.Paused, true);
        WaitFor("Idle");
        check(Folder() == "Idle", "Returning to the left restores the original left idle");
        CheckInterruptions(pet, assets, evidence, check, pump);
    }

    private static void CheckInterruptions(PetWindow pet, string assets, string evidence,
        Action<bool, string> check, Action<int> pump)
    {
        using var manager = new AnimationManager(pet.Dispatcher, _ => { }, assets, pet.CurrentFrame!,
            new AppLogger(evidence), () => 1);
        void Request(PetState state) => manager.SetState(state, true, true);
        void WaitFor(AnimationKind kind, int frame = 0) => WindowsWait.Until(
            () => manager.CurrentKind == kind && manager.CurrentFrameIndex >= frame, pump, $"{kind} {frame}");
        Request(PetState.Idle);
        Request(PetState.WalkingLeft);
        check(manager.HoldsWalkPosition, "A standing start does not slide before lifting a paw");
        var timer = (System.Windows.Threading.DispatcherTimer)typeof(AnimationManager)
            .GetField("_timer", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(manager)!;
        check(!timer.IsEnabled, "Step transitions update on presentation frames without an independent timer");
        WaitFor(AnimationKind.StartLeft, 1);
        var start = manager.CurrentFrameIndex;
        Request(PetState.Idle);
        check(manager.CurrentKind == AnimationKind.StopLeft && manager.CurrentFrameIndex == 3 - start,
            "Stopping before the first step retraces the current start pose");
        Request(PetState.WalkingLeft);
        check(manager.CurrentKind == AnimationKind.StartLeft && manager.CurrentFrameIndex == start,
            "Resuming during a stop continues from the same pose");
        WaitFor(AnimationKind.StartLeft, 2);
        check(!manager.HoldsWalkPosition, "The lifted paw releases the first step before the walk loop");
        WaitFor(AnimationKind.WalkLeft);
        Request(PetState.WalkingRight);
        WaitFor(AnimationKind.TurnRight, 3);
        var pivot = manager.CurrentFrameIndex;
        Request(PetState.Idle);
        check(manager.CurrentKind == AnimationKind.TurnRight && manager.CurrentFrameIndex == pivot,
            "A stop during a pivot keeps the visible angle");
        Request(PetState.WalkingRight);
        check(manager.CurrentKind == AnimationKind.TurnRight && manager.CurrentFrameIndex == pivot,
            "Resuming a pivot keeps its angle and does not restart the first step");
        Request(PetState.Paused);
        WaitFor(AnimationKind.StopRight);
        WaitFor(AnimationKind.Idle);
        check(manager.CurrentKind == AnimationKind.Idle, "A cancelled pivot settles into a paused idle");
        manager.SetState(PetState.WalkingLeft, true, false);
        check(!manager.HoldsWalkPosition && manager.FacingLeft, "Disabled animations never delay travel or lose direction");
    }
}
