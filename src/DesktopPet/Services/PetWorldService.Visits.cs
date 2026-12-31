using DesktopPet.Behaviors;
using DesktopPet.Models;

namespace DesktopPet.Services;

public sealed partial class PetWorldService
{
    private enum VisitPhase { Face, PickUp, Approach, Drop, Offer, Settle }
    private sealed class Visit(LifeAction action, LifeRoute route)
    {
        public LifeAction Action { get; } = action;
        public LifeRoute Route { get; } = route;
        public VisitPhase Phase { get; private set; }
        public double Seconds { get; set; }
        public void Begin(VisitPhase phase) { Phase = phase; Seconds = 0; }
    }

    private Visit? _visit;
    public bool IsVisiting => _visit is not null;
    public bool IsOffering => _visit is { Action: LifeAction.Invite, Phase: VisitPhase.Offer };
    public event Action<LifeAction>? VisitCompleted;
    public event Action? OfferReady;

    public bool StartVisit(LifeAction action, PetPoint? cursor)
    {
        if (_disposed || !_pet.IsVisible || HasActivity || !_settings().EnableAnimations ||
            _state.State is not (PetState.Idle or PetState.Paused) ||
            action is not (LifeAction.Cuddle or LifeAction.Welcome or LifeAction.Invite)) return false;
        var start = _screen.Position(_pet);
        var route = LifeRoute.Plan(start, cursor, PetSize, Area, _pet.FacingLeft);
        if (action == LifeAction.Invite)
        {
            if (!_settings().ToysEnabled || !_pet.HasPose(route.Left ? PetState.PickingUpLeft : PetState.PickingUpRight) ||
                !_pet.HasPose(route.Left ? PetState.DroppingLeft : PetState.DroppingRight) ||
                !_pet.HasPose(route.Left ? PetState.CarryingLeft : PetState.CarryingRight)) return false;
        }
        _visit = new Visit(action, route);
        _walk.Reset();
        if (_pet.FacingLeft != route.Left)
            _state.TryBeginUserMovement(route.Left ? PetState.WalkingLeft : PetState.WalkingRight);
        Start();
        return true;
    }

    private void AdvanceVisit(double dt)
    {
        if (_visit is not { } visit) return;
        if (_disposed || !_pet.IsVisible || _state.State == PetState.Dragging) { Cancel(); return; }
        var left = visit.Route.Left;
        var target = visit.Route.Target;
        var settings = _settings();
        var speed = settings.AnimationSpeedMultiplier;
        var position = _screen.Position(_pet);
        var ground = position.Y + 4 + (_pet.Height - 8) * 228 / 256;
        var d = _toy.Width;
        var walk = left ? PetState.WalkingLeft : PetState.WalkingRight;
        var pickup = left ? PetState.PickingUpLeft : PetState.PickingUpRight;
        var drop = left ? PetState.DroppingLeft : PetState.DroppingRight;
        visit.Seconds += dt;
        var t = visit.Seconds * speed;
        switch (visit.Phase)
        {
            case VisitPhase.Face:
                if (_pet.InTransition) return;
                if (visit.Action is LifeAction.Cuddle or LifeAction.Welcome)
                {
                    if (!_screen.SamePixel(position, target)) _state.TryBeginUserMovement(walk);
                    visit.Begin(VisitPhase.Approach);
                    return;
                }
                d = PixelDiameter(ToySimulation.FitDiameter(ToySimulation.Size *
                    (_pet.Width - 8) / 160 * settings.BallScale, Area));
                _state.TryBeginFetchAction(pickup);
                _pet.UpdateFetchProgress(0);
                var ballX = position.X + 4 + (_pet.Width - 8) * (left ? .15 : .85) - d / 2;
                var ball = ScreenGeometry.Clamp(new(ballX, ground - ToyVisualFactory.GroundContactY(ToyKind.Ball, d)),
                    new(d, d), Area);
                visit.Begin(VisitPhase.PickUp);
                ShowToy(ToyKind.Ball, d, ball);
                return;

            case VisitPhase.PickUp:
                var progress = Math.Min(t / .72, 1);
                _pet.UpdateFetchProgress(progress);
                if (progress >= .45) Place(_toy, MouthToy(left, d, ground));
                if (progress < 1) return;
                if (_screen.SamePixel(position, target))
                {
                    _state.TryBeginFetchAction(drop);
                    _pet.UpdateFetchProgress(0);
                    visit.Begin(VisitPhase.Drop);
                    return;
                }
                _state.TryBeginFetchAction(left ? PetState.CarryingLeft : PetState.CarryingRight);
                Place(_toy, MouthToy(left, d, ground));
                visit.Begin(VisitPhase.Approach);
                return;

            case VisitPhase.Approach:
                if (_pet.HoldsWalkPosition) return;
                var carrying = visit.Action == LifeAction.Invite;
                var pace = carrying ? 95 : visit.Action == LifeAction.Welcome ? 110 : 78;
                var next = _walk.Advance(position, target, pace, dt);
                _screen.MoveWalkStep(_pet, position, _screen.Clamp(next, PetSize));
                if (carrying)
                {
                    Place(_toy, MouthToy(left, d, next.Y + 4 + (_pet.Height - 8) * 228 / 256));
                }
                else _pet.AdvanceWalk(_walk.Distance, dt);
                if (next != target) return;
                if (carrying)
                {
                    _state.TryBeginFetchAction(drop);
                    _pet.UpdateFetchProgress(0);
                    visit.Begin(VisitPhase.Drop);
                }
                else
                {
                    _state.CompleteWalking();
                    visit.Begin(VisitPhase.Settle);
                }
                return;

            case VisitPhase.Drop:
                _pet.UpdateFetchProgress(t / .72);
                if (t < .52)
                {
                    var mouth = MouthToy(left, d, ground);
                    var delivered = ScreenGeometry.Clamp(new(mouth.X, ground - ToyVisualFactory.GroundContactY(ToyKind.Ball, d)),
                        new(d, d), Area);
                    Place(_toy, t < .36 ? mouth : delivered);
                }
                if (t < .72) return;
                _state.CompleteFetchAction();
                visit.Begin(VisitPhase.Offer);
                OfferReady?.Invoke();
                return;

            case VisitPhase.Offer:
                if (visit.Seconds < 4) return;
                goto case VisitPhase.Settle;

            case VisitPhase.Settle:
                if (_pet.InTransition) return;
                var completed = visit.Action;
                Cancel();
                VisitCompleted?.Invoke(completed);
                return;
        }
    }
}
