using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using DesktopPet.Controllers;
using DesktopPet.Models;
using DesktopPet.Views;
using DesktopPet.Behaviors;

namespace DesktopPet.Services;

public sealed partial class PetWorldService : IDisposable
{
    private readonly PetWindow _pet;
    private readonly ScreenBoundsService _screen;
    private readonly PetStateMachine _state;
    private readonly Func<AppSettings> _settings;
    private readonly Window _toy;
    private readonly Window _home;
    private readonly Window _feedingBowl;
    private readonly DispatcherTimer _timer;
    private readonly PresentationClock _walkClock;
    private readonly Stopwatch _clock = new();
    private readonly WalkMotion _walk = new();
    private ToySimulation? _simulation;
    private FetchSequence? _fetch;
    private PetPoint? _dropStart;
    private PetPoint? _deliveredToy;
    private ToyKind _kind;
    private bool _returningHome;
    private long _followStarted;
    private long _pausedAt;
    private bool _disposed;
    private double _lastElapsed;
    private double? _feedingAnchorX;
    public bool IsMoving => _timer.IsEnabled || _walkClock.IsRunning;
    public bool HasActivity => _visit is not null || _fetch is not null || _returningHome || IsFollowingCursor;
    public bool IsPaused { get; private set; }
    public bool IsToyVisible => _toy.IsVisible;
    public bool IsHomeVisible => _home.IsVisible;
    public bool IsFollowingCursor { get; private set; }
    public FetchPhase? CurrentFetchPhase => _fetch?.Phase;
    public event Action<ToyKind>? ToyCaught;
    public event Action<FetchPhase>? FetchPhaseChanged;
    public event Action? HomeReached;
    public event Action? FollowFinished;

    public PetWorldService(PetWindow pet, ScreenBoundsService screen, PetStateMachine state, Func<AppSettings> settings)
    {
        _pet = pet; _screen = screen; _state = state; _settings = settings;
        _toy = PropWindow("DesktopPet 玩具", 32, 32);
        _home = PropWindow("DesktopPet 小窝", 210, 90);
        _feedingBowl = PropWindow("DesktopPet 食盆", 84, 32);
        _feedingBowl.Content = FeedingBowlVisualFactory.Create();
        _timer = new DispatcherTimer(DispatcherPriority.Background, pet.Dispatcher) { Interval = TimeSpan.FromSeconds(1d / 30) };
        _timer.Tick += OnTick;
        _walkClock = new PresentationClock(seconds => AdvanceWorld(Math.Min(seconds, .1)));
    }

    private static Window PropWindow(string title, double width, double height)
    {
        var window = new Window { Title = title, Width = width, Height = height, AllowsTransparency = true,
            WindowStyle = WindowStyle.None, Background = Brushes.Transparent, ShowInTaskbar = false,
            ShowActivated = false, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.Manual,
            IsHitTestVisible = false };
        window.SourceInitialized += (_, _) => NativeWindowService.SetClickThrough(window, true);
        return window;
    }
    private PetSize PetSize => new(_pet.Width, _pet.Height);
    private WorkArea Area => _screen.ActivityWorkArea(PetSize);
    public PetPoint HomeTarget => WorldGeometry.HomePosition(_settings(), PetSize, Area);

    public void Refresh()
    {
        Cancel();
        RefreshAppearance();
    }
    public void RefreshAppearance()
    {
        _toy.Topmost = _settings().Topmost;
        RefreshFeedingBowl();
        if (_disposed || !_pet.IsVisible || !_settings().HomeEnabled) { _home.Hide(); return; }
        var area = Area;
        _home.Width = Math.Max(1, Math.Min(210, area.Width));
        _home.Height = Math.Max(1, Math.Min(90, area.Height));
        _home.Content = HomeArt(_settings().HomeTheme);
        _home.Topmost = _settings().Topmost;
        var target = HomeTarget;
        var point = ScreenGeometry.Clamp(new(target.X + (_pet.Width - _home.Width) / 2,
            target.Y + _pet.Height - _home.Height + 10), new(_home.Width, _home.Height), area);
        _home.Show();
        Place(_home, point);
    }
    public void RefreshFeedingBowl()
    {
        if (_disposed) return;
        if (!_pet.IsVisible || !_state.IsVisible || _state.State != PetState.Feeding)
        {
            _feedingAnchorX = null;
            _feedingBowl.Hide();
            return;
        }
        var area = Area;
        if (_feedingBowl.Owner is null) _feedingBowl.Owner = _pet;
        _feedingAnchorX ??= _pet.CurrentMouthAnchor.X;
        _feedingBowl.Width = Math.Max(1, Math.Min(_pet.Width * .30 * _settings().FeedingBowlScale,
            Math.Min(area.Width, area.Height * 84 / 32)));
        _feedingBowl.Height = Math.Max(1, _feedingBowl.Width * 32 / 84);
        _feedingBowl.Topmost = _settings().Topmost;
        var petPosition = _screen.Position(_pet);
        var point = ScreenGeometry.Clamp(new(petPosition.X + 4 + (_pet.Width - 8) * _feedingAnchorX.Value - _feedingBowl.Width / 2,
            petPosition.Y + 4 + (_pet.Height - 8) * .92 - _feedingBowl.Height),
            new(_feedingBowl.Width, _feedingBowl.Height), area);
        _feedingBowl.Show();
        Place(_feedingBowl, point);
    }
    public bool Throw(ToyKind kind)
    {
        if (_disposed || !_pet.IsVisible || !_settings().ToysEnabled || _state.State == PetState.Dragging) return false;
        PetPoint? offeredBall = kind == ToyKind.Ball && IsOffering ? _screen.Position(_toy) : null;
        ResetActivity(keepToy: offeredBall.HasValue);
        var area = Area;
        var position = _screen.Position(_pet);
        _kind = kind;
        var toyScale = kind == ToyKind.Ball ? _settings().BallScale : _settings().FrisbeeScale;
        var diameter = offeredBall.HasValue ? _toy.Width :
            PixelDiameter(ToySimulation.Size * Math.Max(0, _pet.Width - 8) / 160 * toyScale);
        var left = FetchSequence.ThrowLeft(position, PetSize, area, offeredBall, diameter);
        if (!_state.TryBeginUserMovement(left ? PetState.RunningLeft : PetState.RunningRight))
        {
            _toy.Hide();
            return false;
        }
        FetchSequence CreateFetch(double size) => new(kind, position, PetSize, area, left,
            Math.Max(150, BehaviorPolicy.PixelsPerSecond(_settings().MoveSpeed) * 3.2),
            _settings().AnimationSpeedMultiplier, size, _pet.ExpectedAnimationDuration(PetState.Happy).TotalSeconds,
            offeredBall);
        _fetch = CreateFetch(diameter);
        // Transparent HWND creation rounds dimensions to whole physical pixels.
        // Apply that rounding to physics too, including a portrait skin's floor cap.
        var fittedDiameter = PixelDiameter(_fetch.Simulation.Diameter);
        if (Math.Abs(fittedDiameter - _fetch.Simulation.Diameter) > .000001)
            _fetch = CreateFetch(fittedDiameter);
        _simulation = _fetch.Simulation;
        if (offeredBall is null) ShowToy(kind, _simulation.Diameter, _fetch.ToyPosition);
        Start();
        return true;
    }

    private void ShowToy(ToyKind kind, double diameter, PetPoint position)
    {
        _toy.Width = _toy.Height = diameter;
        _toy.Content = new Viewbox { Child = ToyVisualFactory.Create(kind), Stretch = Stretch.Uniform };
        _toy.Topmost = _settings().Topmost;
        // Show can trigger a nested WPF render. Place the hidden HWND before its first visible frame.
        Place(_toy, position);
        _toy.Show();
    }
    private double PixelDiameter(double diameter) => Math.Floor(diameter * _screen.CurrentMonitor.Scale + 1e-9)
        / _screen.CurrentMonitor.Scale;
    public bool ReturnHome()
    {
        if (_disposed || !_pet.IsVisible || !_settings().HomeEnabled || _state.State == PetState.Dragging) return false;
        Cancel();
        var target = HomeTarget;
        var here = _screen.Position(_pet);
        var left = WalkMotion.FaceLeft(target.X - here.X, target.Y - here.Y, _pet.FacingLeft);
        if (!_state.TryBeginUserMovement(left ? PetState.WalkingLeft : PetState.WalkingRight)) return false;
        _returningHome = true;
        Start();
        return true;
    }
    public bool FollowCursor()
    {
        if (_disposed || !_pet.IsVisible || _state.State == PetState.Dragging) return false;
        Cancel();
        IsFollowingCursor = true;
        _followStarted = Stopwatch.GetTimestamp();
        Start();
        return true;
    }
    private void Start()
    {
        IsPaused = false;
        if (_visit is not null || _returningHome || IsFollowingCursor && _state.State is PetState.WalkingLeft or PetState.WalkingRight)
            _walkClock.Start();
        else
            StartTimer();
    }

    // Poll a resting cursor at the existing low rate. Only active walking needs
    // display refreshes. Toy physics continues to use its own elapsed time.
    private void StartTimer()
    {
        _lastElapsed = 0;
        _clock.Restart();
        _timer.Start();
    }

    public void Pause()
    {
        if (_disposed || !HasActivity || IsPaused) return;
        IsPaused = true;
        _pausedAt = Stopwatch.GetTimestamp();
        _walkClock.Stop();
        _timer.Stop();
        _clock.Stop();
    }
    public void Resume()
    {
        if (_disposed || !HasActivity || !IsPaused) return;
        if (IsFollowingCursor) _followStarted += Stopwatch.GetTimestamp() - _pausedAt;
        Start();
    }
    private void Place(Window prop, PetPoint point) => NativeWindowService.Place(prop,
        _screen.CurrentMonitor.ToPixels(point), _screen.CurrentMonitor.Scale);
    private void OnTick(object? sender, EventArgs e)
    {
        var elapsed = _clock.Elapsed.TotalSeconds;
        var dt = Math.Clamp(elapsed - _lastElapsed, 0, .1);
        _lastElapsed = elapsed;
        AdvanceWorld(dt);
    }

    private void AdvanceWorld(double dt)
    {
        if (IsPaused) return;
        if (_visit is not null) { AdvanceVisit(dt); return; }
        var validState = _state.State is PetState.WalkingLeft or PetState.WalkingRight or
            PetState.RunningLeft or PetState.RunningRight ||
            (_fetch is not null && PetStateMachine.IsFetchAction(_state.State)) ||
            (IsFollowingCursor && _state.State is PetState.Idle or PetState.Paused);
        if (_disposed || !_pet.IsVisible || !validState) { Cancel(); return; }
        if (_fetch is not null) { AdvanceFetch(dt); return; }
        var position = _screen.Position(_pet);
        PetPoint target;
        if (IsFollowingCursor)
        {
            if (Stopwatch.GetElapsedTime(_followStarted).TotalSeconds >= 30)
            { Cancel(); FollowFinished?.Invoke(); return; }
            if (!NativeWindowService.TryGetCursorPosition(out var pixels)) { RestBetweenSteps(); return; }
            var cursor = _screen.CurrentMonitor.ToDip(new(pixels.X, pixels.Y));
            var bounds = _screen.WorkArea;
            if (cursor.X < bounds.Left || cursor.X > bounds.Right || cursor.Y < bounds.Top || cursor.Y > bounds.Bottom)
            { RestBetweenSteps(); return; }
            target = WalkMotion.FollowTarget(cursor, position, PetSize, Area,
                _state.State is PetState.WalkingLeft or PetState.WalkingRight);
            if (target == position) { RestBetweenSteps(); return; }
        }
        else if (_returningHome)
        {
            target = HomeTarget;
            if (_screen.SamePixel(position, target)) { ArriveHome(); return; }
        }
        else { Cancel(); return; }
        var dx = target.X - position.X; var dy = target.Y - position.Y;
        var speed = Math.Max(100, BehaviorPolicy.PixelsPerSecond(_settings().MoveSpeed) * 1.8);
        var left = WalkMotion.FaceLeft(dx, dy, _pet.FacingLeft);
        _state.TryBeginUserMovement(left ? PetState.WalkingLeft : PetState.WalkingRight);
        if (!_walkClock.IsRunning)
        {
            _timer.Stop();
            _clock.Stop();
            _walkClock.Start();
            return;
        }
        if (_pet.HoldsWalkPosition) { _walk.Reset(); return; }
        var next = _walk.Advance(position, target, speed, dt);
        _screen.MoveWalkStep(_pet, position, _screen.Clamp(next, PetSize));
        _pet.AdvanceWalk(_walk.Distance, dt);
        if (_returningHome && next == target) ArriveHome();
    }

    private void ArriveHome()
    {
        Cancel();
        HomeReached?.Invoke();
    }

    private void RestBetweenSteps()
    {
        _walk.Reset();
        if (_walkClock.IsRunning)
        {
            _walkClock.Stop();
            if (IsFollowingCursor) StartTimer();
        }
        _state.CompleteWalking();
    }

    private void AdvanceFetch(double seconds)
    {
        if (_fetch is null || IsPaused) return;
        var valid = _state.State is PetState.RunningLeft or PetState.RunningRight || PetStateMachine.IsFetchAction(_state.State);
        if (_disposed || !_pet.IsVisible || !valid) { Cancel(); return; }
        var previous = _fetch.Phase;
        _fetch.Advance(seconds);
        if (_fetch.IsComplete)
        {
            var kind = _kind;
            Cancel();
            ToyCaught?.Invoke(kind);
            return;
        }
        var left = _fetch.FacingLeft;
        var pose = _fetch.Phase switch
        {
            FetchPhase.Jumping => left ? PetState.JumpingLeft : PetState.JumpingRight,
            FetchPhase.PickingUp => left ? PetState.PickingUpLeft : PetState.PickingUpRight,
            FetchPhase.Returning => left ? PetState.CarryingLeft : PetState.CarryingRight,
            FetchPhase.Dropping => left ? PetState.DroppingLeft : PetState.DroppingRight,
            FetchPhase.Celebrating => PetState.Celebrating,
            _ => left ? PetState.RunningLeft : PetState.RunningRight,
        };
        if (PetStateMachine.IsFetchAction(pose)) _state.TryBeginFetchAction(pose);
        else _state.TryBeginUserMovement(pose);
        _screen.Move(_pet, _fetch.PetPosition);
        if (_fetch.Phase is FetchPhase.Jumping or FetchPhase.PickingUp or FetchPhase.Dropping or FetchPhase.Celebrating)
            _pet.UpdateFetchProgress(_fetch.PhaseProgress);
        var toyPosition = _fetch.ToyPosition;
        var diameter = _fetch.Simulation.Diameter;
        var mouthToy = MouthToy(left, diameter, _fetch.GroundLine);
        if (_fetch.ToyIsAttached) toyPosition = mouthToy;
        if (_fetch.Phase == FetchPhase.Dropping)
        {
            if (_fetch.PhaseProgress < .5) toyPosition = mouthToy;
            else
            {
                _dropStart ??= mouthToy;
                _deliveredToy ??= ScreenGeometry.Clamp(new(_dropStart.Value.X,
                    _fetch.GroundLine - ToyVisualFactory.GroundContactY(_kind, diameter)),
                    new(diameter, diameter), Area);
                var drop = Math.Clamp((_fetch.PhaseProgress - .5) * 2, 0, 1);
                toyPosition = new(_dropStart.Value.X, _dropStart.Value.Y + (_deliveredToy.Value.Y - _dropStart.Value.Y) * drop * drop);
            }
        }
        if (_fetch.Phase == FetchPhase.Celebrating && _deliveredToy is { } delivered) toyPosition = delivered;
        Place(_toy, toyPosition);
        if (_toy.Content is FrameworkElement art) art.RenderTransform = new RotateTransform(
            _fetch.ToyIsAttached || _fetch.Phase is FetchPhase.Dropping or FetchPhase.Celebrating ? 0 : _fetch.ToyAngle,
            diameter / 2, diameter / 2);
        if (_fetch.Phase != previous) FetchPhaseChanged?.Invoke(_fetch.Phase);
    }
    private PetPoint MouthToy(bool left, double diameter, double ground)
    {
        var mouth = _pet.CurrentMouthAnchor;
        var position = _screen.Position(_pet);
        return ScreenGeometry.Clamp(new(position.X + 4 + (_pet.Width - 8) * mouth.X - diameter / 2 +
            (left ? -5 : 5) * (diameter / ToySimulation.Size),
            Math.Min(ground - diameter, position.Y + 4 + (_pet.Height - 8) * mouth.Y - diameter / 4)),
            new(diameter, diameter), Area);
    }

    public void Cancel() => ResetActivity(keepToy: false);

    private void ResetActivity(bool keepToy)
    {
        _visit = null;
        IsPaused = false;
        _pausedAt = 0;
        _timer.Stop(); _clock.Reset(); _fetch?.Cancel(); _fetch = null; _dropStart = null; _deliveredToy = null;
        _simulation = null; _returningHome = false; IsFollowingCursor = false;
        if (!keepToy) _toy.Hide();
        RestBetweenSteps();
        _state.CompleteFetchAction();
    }
    public void Hide() { Cancel(); _home.Hide(); _feedingBowl.Hide(); _feedingAnchorX = null; }
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true; Hide(); _timer.Tick -= OnTick; _toy.Close(); _home.Close(); _feedingBowl.Close();
        VisitCompleted = null; OfferReady = null;
        ToyCaught = null; FetchPhaseChanged = null; HomeReached = null; FollowFinished = null;
    }
    private static FrameworkElement HomeArt(HomeTheme theme)
    {
        return PetHomeVisualFactory.Create(theme);
    }
}
