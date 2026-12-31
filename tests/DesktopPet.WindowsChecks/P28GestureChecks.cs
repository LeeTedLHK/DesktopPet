using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopPet.Animations;
using DesktopPet.Controllers;
using DesktopPet.Models;
using DesktopPet.Services;
using DesktopPet.Views;

internal static class P28GestureChecks
{
    private static byte[] Pixels(BitmapSource source)
    {
        var pixels = new byte[source.PixelWidth * source.PixelHeight * 4];
        new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0)
            .CopyPixels(pixels, source.PixelWidth * 4, 0);
        return pixels;
    }

    private static bool IsReflection(BitmapSource left, BitmapSource right)
    {
        if (left.PixelWidth != right.PixelWidth || left.PixelHeight != right.PixelHeight) return false;
        var a = Pixels(left); var b = Pixels(right);
        for (var y = 0; y < left.PixelHeight; y++)
        for (var x = 0; x < left.PixelWidth; x++)
        {
            var p = (y * left.PixelWidth + x) * 4;
            var q = (y * left.PixelWidth + left.PixelWidth - 1 - x) * 4;
            if (!a.AsSpan(p, 4).SequenceEqual(b.AsSpan(q, 4))) return false;
        }
        return true;
    }

    public static void Run(PetWindow pet, PetWorldService world, AnimationManager manager,
        PetController controller, Action<bool, string> check, Action<int> pump,
        Action<FrameworkElement, string> render, string evidence)
    {
        foreach (var action in new[] { PetState.Happy, PetState.Petting, PetState.Sleeping,
                     PetState.Yawning, PetState.Stretching, PetState.Dragging, PetState.Feeding,
                     PetState.LookingLeft, PetState.LookingRight })
        {
            pet.UpdateAnimation(PetState.WalkingLeft, false);
            pet.UpdateAnimation(action, true);
            var left = pet.CurrentFrame!;
            var anchor = pet.CurrentMouthAnchor;
            pet.UpdateAnimation(PetState.WalkingRight, false);
            var opposite = action switch
            {
                PetState.LookingLeft => PetState.LookingRight,
                PetState.LookingRight => PetState.LookingLeft,
                _ => action
            };
            pet.UpdateAnimation(opposite, true);
            check(IsReflection(left, pet.CurrentFrame!), $"{action} faces the resting direction with a full mirrored pose");
            if (action == PetState.Feeding)
                check(Math.Abs(anchor.X + pet.CurrentMouthAnchor.X - 1) < 1e-6,
                    "The feeding mouth anchor follows the mirrored head");
        }

        var completed = 0;
        void OnCompleted(AnimationKind kind) { if (kind == AnimationKind.LookLeft) completed++; }
        manager.PlaybackCompleted += OnCompleted;
        try
        {
            pet.UpdateAnimation(PetState.Idle, false);
            pet.UpdateAnimation(PetState.LookingLeft, true);
            var neutral = pet.CurrentFrame;
            pump(800);
            var gaze = pet.CurrentFrame;
            pump(390);
            check(!ReferenceEquals(neutral, gaze) && ReferenceEquals(gaze, pet.CurrentFrame),
                "Watching the cursor holds the gaze without repeated head snaps");
            pump(1200);
            check(completed == 1 && ReferenceEquals(neutral, pet.CurrentFrame),
                "A single glance returns to the starting pose with the requested logical direction");
        }
        finally { manager.PlaybackCompleted -= OnCompleted; }

        pet.UpdateAnimation(PetState.WalkingRight, false);
        pet.UpdateAnimation(PetState.Idle, false);
        typeof(PetController).GetField("_lastFeed", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(controller, DateTime.MinValue);
        controller.Feed();
        var bowl = (Window)typeof(PetWorldService).GetField("_feedingBowl", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(world)!;
        var screen = (ScreenBoundsService)typeof(PetWorldService).GetField("_screen", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(world)!;
        var first = screen.Position(bowl);
        check(bowl.IsVisible && first.X + bowl.Width / 2 > screen.Position(pet).X + pet.Width / 2,
            "A right-facing meal places the bowl on the right");
        pump(520);
        P10FeedingChecks.RenderScene(pet, bowl, screen, render, Path.Combine(evidence, "p28-meal-right.png"));
        check(bowl.IsVisible && screen.Position(bowl) == first && pet.CurrentMouthAnchor.X > .5 &&
            pet.CurrentMouthAnchor.Y > .8, "The mirrored mouth lowers while the bowl stays planted");
        WindowsWait.Until(() => !bowl.IsVisible, pump, "right-facing meal completion");
    }
}
