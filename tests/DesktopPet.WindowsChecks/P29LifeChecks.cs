using System.Reflection;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using DesktopPet.Animations;
using DesktopPet.Behaviors;
using DesktopPet.Controllers;
using DesktopPet.Models;
using DesktopPet.Services;
using DesktopPet.Views;

internal static class P29LifeChecks
{
    private static T Field<T>(object source, string name) =>
        (T)source.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(source)!;

    public static void Run(PetController controller, PetWindow pet, ScreenBoundsService screen,
        Action<bool, string> check, Action<int> pump)
    {
        var initial = controller.Settings;
        var state = Field<PetStateMachine>(controller, "_state");
        var manager = Field<AnimationManager>(pet, "_animationManager");
        var behavior = Field<BehaviorManager>(controller, "_behavior");
        var world = Field<PetWorldService>(controller, "_world");
        var toy = Field<Window>(world, "_toy");
        var position = screen.Position(pet);
        var size = new PetSize(168, 168);
        var area = screen.ActivityWorkArea(size);
        var start = new PetPoint(area.Left + (area.Width - size.Width) / 2 - 90, area.Top + (area.Height - size.Height) / 2);
        void Until(Func<bool> condition, string name, int ms = 4000) => WindowsWait.Until(condition, pump, name, ms);
        var options = initial with { AutoBehaviorEnabled = false, EnableAnimations = true, AnimationSpeedMultiplier = 2,
            PetScale = 1, NightSleepEnabled = false, CursorTrackingEnabled = false, NaturalBehaviorsEnabled = true,
            ProactiveEnabled = true, ToysEnabled = true, HomeEnabled = false, FocusQuietEnabled = true,
            SpeechBubblesEnabled = false, GrowthEnabled = true };
        try
        {
            controller.StopFocus();
            controller.StopPlay();
            controller.ApplySettings(options);
            controller.ShowPet();
            screen.Move(pet, start);
            var affection = controller.Companion.Profile.Affection;
            var plays = controller.Companion.Profile.Journal.PlayCount;
            foreach (var (action, pose) in new[] { (LifeAction.Blink, PetState.Blinking), (LifeAction.Tilt, PetState.Tilting),
                         (LifeAction.Wag, PetState.Wagging), (LifeAction.Sit, PetState.Sitting), (LifeAction.Lie, PetState.LyingDown) })
            {
                controller.PreviewLife(action);
                check(state.State == pose && manager.CurrentKind == AnimationDefinition.ForState(pose),
                    $"P29 {action} starts while automatic play is paused");
                if (pose == PetState.Sitting)
                {
                    Until(() => manager.CurrentFrameIndex >= 3, "sit halfway");
                    controller.SetTrayMenuOpen(true);
                    var before = manager.CurrentFrameIndex;
                    pump(245);
                    check(state.State == pose && manager.CurrentFrameIndex == before, "P29 menu holds the seated transition");
                    controller.SetTrayMenuOpen(false);
                }
                if (pose == PetState.LyingDown)
                {
                    Until(() => manager.CurrentFrameIndex >= 14, "alert rest");
                    var clip = Field<AnimationClip>(manager, "_currentClip");
                    check(Path.GetFileName(clip.Frames[manager.CurrentFrameIndex].Path) == "liedown_003.png" &&
                        clip.Frames.All(frame => Path.GetFileName(frame.Path) is not ("liedown_004.png" or "liedown_005.png")),
                        "P30 alert rest stays head-up and never uses chin-down or sleeping poses");
                }
                Until(() => state.State == PetState.Paused, $"{action} return to rest");
                check(manager.CurrentKind == AnimationKind.Idle, $"P29 {action} returns to idle");
            }
            controller.ApplySettings(options with { AutoBehaviorEnabled = true });
            behavior.Resume(TimeSpan.FromMinutes(1));
            state.TryBeginSleeping();
            Until(() => manager.CurrentKind == AnimationKind.LieDown && manager.CurrentFrameIndex >= 3, "sleep entry");
            var picture = pet.CurrentFrame;
            state.CompleteSleeping();
            check(ReferenceEquals(picture, pet.CurrentFrame), "P29 waking mid-descent reverses from the displayed pose");
            Until(() => !pet.InTransition, "rise from nap");
            check(manager.CurrentKind == AnimationKind.Idle, "P29 waking returns to idle");
            state.TryBeginSleeping();
            Until(() => manager.CurrentKind == AnimationKind.Sleep, "full sleep");
            controller.PreviewLife(LifeAction.Lie);
            var awake = Field<AnimationClip>(manager, "_currentClip");
            check(state.State == PetState.LyingDown && awake.RestDepth == 9 &&
                Path.GetFileName(awake.Frames[manager.CurrentFrameIndex].Path) == "liedown_003.png",
                "P30 requesting alert rest while asleep joins directly at the awake pose");
            Until(() => state.State == PetState.Idle, "rise from alert rest");

            controller.ApplySettings(options);
            screen.Move(pet, start);
            var cursor = new PetPoint(start.X + 410, start.Y + 84);
            check(world.StartVisit(LifeAction.Invite, cursor), "P29 starts invitation with a fixed target");
            Until(() => state.State == PetState.CarryingRight, "pickup and carry");
            pump(380);
            var ball = screen.Position(toy);
            var dog = screen.Position(pet);
            var mouthX = dog.X + 4 + (pet.Width - 8) * pet.CurrentMouthAnchor.X;
            check(world.IsToyVisible && dog.X > start.X && Math.Abs(ball.X + toy.Width / 2 - mouthX - 5 * toy.Width / 32) < 2,
                "P29 active invitation carries the ball at the current mouth");
            Until(() => world.IsOffering, "invitation delivery", 5000);
            check(world.IsToyVisible && screen.Position(pet).X + pet.Width < cursor.X,
                "P29 puts the ball down and waits without covering the cursor");
            check(plays == controller.Companion.Profile.Journal.PlayCount && affection == controller.Companion.Profile.Affection,
                "P29 automatic play does not farm journal or care rewards");
            var offerPet = screen.Pixels(pet);
            var offerBall = screen.Pixels(toy);
            controller.SetTrayMenuOpen(true);
            pump(180);
            check(world.IsPaused && screen.Pixels(toy) == offerBall, "P30 menu freezes the offered ball");
            controller.SetTrayMenuOpen(false);
            var surface = Field<FrameworkElement>(pet, "PetSurface");
            void ClickPart(string name, RoutedEvent routedEvent) =>
                typeof(PetController).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(controller, [surface, new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                        { RoutedEvent = routedEvent }]);
            ClickPart("OnMouseDown", UIElement.MouseLeftButtonDownEvent);
            Console.WriteLine($"P30 offered pet {offerPet}, ball {offerBall}. On press pet {screen.Pixels(pet)}, ball {screen.Pixels(toy)}, captured {surface.IsMouseCaptured}, visible {world.IsToyVisible}, offering {world.IsOffering}, paused {world.IsPaused}.");
            check(world.IsToyVisible && screen.Pixels(toy) == offerBall && screen.Pixels(pet) == offerPet,
                "P30 pressing the dog leaves the offered ball in place");
            ClickPart("OnMouseUp", UIElement.MouseLeftButtonUpEvent);
            check(world.CurrentFetchPhase == FetchPhase.Chasing && !world.IsVisiting &&
                screen.Pixels(pet) == offerPet && screen.Pixels(toy) == offerBall,
                "P30 click launches the ball at its offered position without moving the dog");
            Until(() => world.CurrentFetchPhase == FetchPhase.Returning, "return to invitation", 7000);
            check(screen.Pixels(pet).Y == offerPet.Y && Math.Abs(screen.Pixels(pet).X - offerPet.X) > 15,
                "P30 chase stays at invitation height");
            Until(() => world.CurrentFetchPhase == FetchPhase.Dropping, "offer returned", 6000);
            check(screen.Pixels(pet) == offerPet, "P30 delivery ends at the invitation point");
            controller.StopPlay();
            screen.Move(pet, start);
            var manualStart = screen.Pixels(pet);
            controller.ThrowToy(ToyKind.Ball);
            check(world.CurrentFetchPhase == FetchPhase.Chasing && screen.Pixels(pet) == manualStart,
                "P31 ordinary throws use the new position after a previous invitation");
            controller.StopPlay();
            controller.PreviewLife(LifeAction.Invite);
            Until(() => world.IsOffering, "second invitation");
            ClickPart("OnMouseDown", UIElement.MouseLeftButtonDownEvent);
            surface.ReleaseMouseCapture();
            check(!world.HasActivity && !world.IsToyVisible, "P30 lost capture cancels the offer without throwing");
            controller.PreviewLife(LifeAction.Invite);
            Until(() => world.IsOffering, "third invitation");
            controller.PetHead();
            check(!world.HasActivity && !world.IsToyVisible && state.State == PetState.Petting,
                "P29 a manual interaction supersedes the offer");
            Until(() => state.State == PetState.Paused, "petting finished");

            controller.PreviewLife(LifeAction.Cuddle);
            Until(() => !world.HasActivity, "cuddle arrival");
            check(state.State == PetState.Tilting, "P29 a cuddle includes an expressive head tilt");
            Until(() => state.State == PetState.Paused, "cuddle finished");
            controller.ApplySettings(options with { AutoBehaviorEnabled = true });
            behavior.Resume(TimeSpan.FromMinutes(1));
            // Run both samples through the same entry point as the native poll, without mixing
            // synthetic presence and actual keyboard activity from this machine.
            var observe = typeof(BehaviorManager).GetMethod("ObservePresence", BindingFlags.Instance | BindingFlags.NonPublic)!;
            bool Observe(TimeSpan idle) => (bool)observe.Invoke(behavior, [idle])!;
            check(!Observe(TimeSpan.FromMinutes(4)) && Observe(TimeSpan.Zero),
                "P29 an idle to active edge schedules a greeting");
            Until(() => state.State == PetState.Wagging, "return greeting");
            check(!world.IsToyVisible, "P29 simulated return after absence triggers a wag with no ball");
            Until(() => state.State == PetState.Idle, "end of greeting");

            check(behavior.LifeRequested!(LifeAction.Welcome), "P29 starts automatic greeting");
            controller.StartFocus();
            check(!world.IsToyVisible && !world.IsVisiting && !world.IsMoving && state.State == PetState.Idle,
                "P29 quiet focus interrupts spontaneous greeting");
            controller.StopFocus();
            controller.PreviewLife(LifeAction.Invite);
            Until(() => world.IsToyVisible, "new offer");
            controller.HidePet();
            check(!world.HasActivity && !world.IsMoving && !world.IsToyVisible, "P29 hiding clears visit, clock and toy");
        }
        finally
        {
            controller.SetTrayMenuOpen(false);
            controller.StopFocus();
            controller.StopPlay();
            controller.ApplySettings(initial);
            controller.ShowPet();
            screen.Move(pet, position);
        }
    }
}
