using System.Windows.Threading;
using DesktopPet.Controllers;
using DesktopPet.Models;
using DesktopPet.Services;
using DesktopPet.Views;

namespace DesktopPet.Behaviors;

public sealed class BehaviorManager : IDisposable
{
    private readonly PetWindow _window;
    private readonly PetStateMachine _stateMachine;
    private readonly ScreenBoundsService _screen;
    private readonly Func<AppSettings> _settings;
    private readonly Func<PetProfile> _profile;
    private readonly LifePlanner _life = new();
    private readonly System.Diagnostics.Stopwatch _session = System.Diagnostics.Stopwatch.StartNew();
    public Func<LifeAction, bool>? LifeRequested { get; set; }
    public void NoteContact() => _life.Touched(_session.Elapsed);
    private readonly Random _random = new();
    private readonly DispatcherTimer _decisionTimer;
    private readonly PresentationClock _movementClock;
    private readonly DispatcherTimer _sleepTimer;
    private readonly DispatcherTimer _contextTimer;
    private readonly WalkMotion _walk = new();
    private double _targetX;
    private bool _suspended;
    private bool _disposed;
    private bool _nightSleep;
    private PetState? _timedAction;
    private DateTime _wakeUntil;
    private DateTime _nextLook;
    private System.Windows.Point? _lastCursor;

    public event Action<string>? SpeechRequested;

    public event Action? MovementFinished;
    public event Action? HomeSleepRequested;

    public BehaviorManager(PetWindow window, PetStateMachine stateMachine,
        ScreenBoundsService screen, Func<AppSettings> settings, Func<PetProfile>? profile = null)
    {
        _window = window;
        _stateMachine = stateMachine;
        _screen = screen;
        _settings = settings;
        _profile = profile ?? (() => new PetProfile());
        _decisionTimer = new DispatcherTimer(DispatcherPriority.Background, window.Dispatcher);
        _decisionTimer.Tick += OnDecision;
        _movementClock = new PresentationClock(OnMovement);
        _sleepTimer = new DispatcherTimer(DispatcherPriority.Background, window.Dispatcher);
        _sleepTimer.Tick += OnSleep;
        _contextTimer = new DispatcherTimer(DispatcherPriority.Background, window.Dispatcher)
        { Interval = TimeSpan.FromMilliseconds(500) };
        _contextTimer.Tick += OnContext;
    }

    private bool CanSchedule => !_disposed && !_suspended && _stateMachine.IsVisible &&
        _stateMachine.AutoBehaviorEnabled && _stateMachine.State == PetState.Idle;

    public void Suspend(bool preserveSleep = false)
    {
        if (preserveSleep && IsContinuingSleep)
        {
            PauseScheduling();
            return;
        }
        _suspended = true;
        StopTimers();
    }

    public void Resume(TimeSpan? minimumDelay = null)
    {
        if (_disposed) return;
        _suspended = false;
        Refresh(minimumDelay);
    }

    public void PauseScheduling()
    {
        _suspended = true;
        _decisionTimer.Stop();
        _movementClock.Stop();
        _contextTimer.Stop();
    }

    public void Refresh(TimeSpan? minimumDelay = null)
    {
        if (!_disposed && IsContinuingSleep)
        {
            // Passive menu/settings changes keep the existing sleep and nap
            // deadline. Explicit interaction, hiding and disposal still reset it.
            _decisionTimer.Stop();
            _movementClock.Stop();
            _contextTimer.Stop();
            if (!_suspended && _stateMachine.AutoBehaviorEnabled) _contextTimer.Start();
            return;
        }
        StopTimers();
        Schedule(minimumDelay);
        if (!_disposed && !_suspended && _stateMachine.IsVisible && _stateMachine.AutoBehaviorEnabled)
            _contextTimer.Start();
    }

    private bool IsContinuingSleep
    {
        get
        {
            if (!_stateMachine.IsVisible || _stateMachine.State != PetState.Sleeping) return false;
            if (_timedAction == PetState.Sleeping) return true;
            var settings = _settings();
            return _nightSleep && settings.NightSleepEnabled && CompanionPolicy.IsSleepTime(DateTime.Now.Hour,
                settings.NightSleepStartHour, settings.NightSleepEndHour);
        }
    }

    private void StopTimers()
    {
        _decisionTimer.Stop();
        _movementClock.Stop();
        _sleepTimer.Stop();
        _contextTimer.Stop();
        _nightSleep = false;
        _timedAction = null;
        _stateMachine.CompleteWalking();
        _stateMachine.CompleteSleeping();
        _stateMachine.CancelNaturalAction();
    }

    private void Schedule(TimeSpan? minimumDelay = null)
    {
        if (!CanSchedule) return;
        var options = _settings();
        var delay = BehaviorPolicy.NextWait(_random, options.BehaviorFrequency) * PersonalityPolicy.WaitMultiplier(options.PetPersonality);
        if (minimumDelay.HasValue && delay < minimumDelay.Value) delay = minimumDelay.Value;
        _decisionTimer.Interval = delay;
        _decisionTimer.Start();
    }

    private bool RequestLife(LifeAction? action)
    {
        if (action is not { } selected || LifeRequested?.Invoke(selected) != true) return false;
        _life.Started(selected, _session.Elapsed);
        return true;
    }

    private void OnDecision(object? sender, EventArgs e)
    {
        _decisionTimer.Stop();
        if (!CanSchedule) return;
        var options = _settings();
        var profile = _profile();
        var daylight = !options.NightSleepEnabled || !CompanionPolicy.IsSleepTime(DateTime.Now.Hour,
            options.NightSleepStartHour, options.NightSleepEndHour);
        if (daylight && !_window.InTransition && RequestLife(_life.Choose(_session.Elapsed, options, profile,
                _lastCursor.HasValue))) return;
        var action = PersonalityPolicy.NextAction(_random, options.PetPersonality, options.NaturalBehaviorsEnabled,
            options.GrowthEnabled && profile.Energy < 25);
        if (action == PetState.Idle)
        {
            if (daylight && options.EnableAnimations && options.NaturalBehaviorsEnabled && !_window.InTransition &&
                RequestLife(_life.IdlePose(_session.Elapsed, _random))) return;
            Schedule();
            return;
        }

        if (action is PetState.Sleeping or PetState.Stretching or PetState.Yawning)
        {
            if (!_stateMachine.TryBeginNaturalAction(action))
            {
                Schedule();
                return;
            }

            _timedAction = action;
            _sleepTimer.Interval = action == PetState.Sleeping ? BehaviorPolicy.SleepDuration(_random) :
                _settings().EnableAnimations ? _window.ExpectedAnimationDuration(action) + TimeSpan.FromSeconds(1) :
                TimeSpan.FromSeconds(2.5);
            _sleepTimer.Start();
            return;
        }

        var direction = action == PetState.WalkingLeft ? -1 : 1;
        var position = _screen.Position(_window);
        _targetX = _screen.Clamp(new PetPoint(position.X +
            direction * BehaviorPolicy.NextDistance(_random), position.Y),
            new PetSize(_window.Width, _window.Height)).X;
        if (Math.Abs(_targetX - position.X) < 1 || !_stateMachine.TryBeginWalk(action))
        {
            Schedule();
            return;
        }

        _walk.Reset();
        _movementClock.Start();
    }

    private void OnMovement(double seconds)
    {
        if (_disposed || _suspended || !_stateMachine.IsVisible || !_stateMachine.AutoBehaviorEnabled ||
            _stateMachine.State is not (PetState.WalkingLeft or PetState.WalkingRight))
        {
            Refresh();
            return;
        }

        var delta = Math.Min(seconds, .1);
        if (_window.HoldsWalkPosition) return;
        var position = _screen.Position(_window);
        var target = new PetPoint(_targetX, position.Y);
        var next = _walk.Advance(position, target, BehaviorPolicy.PixelsPerSecond(_settings().MoveSpeed), delta);
        var point = _screen.Clamp(next, new PetSize(_window.Width, _window.Height));
        _screen.MoveWalkStep(_window, position, point);
        _window.AdvanceWalk(_walk.Distance, delta);
        if (next == target || Math.Abs(point.X - next.X) > 0.1)
        {
            _movementClock.Stop();
            _stateMachine.CompleteWalking();
            MovementFinished?.Invoke();
            Schedule();
        }
    }

    private void OnSleep(object? sender, EventArgs e)
    {
        _sleepTimer.Stop();
        if (_timedAction is { } action) _stateMachine.CompleteTemporaryAction(action);
        _timedAction = null;
        Schedule();
    }

    public void DelayNightSleep()
    {
        _wakeUntil = DateTime.UtcNow.AddSeconds(15);
        _nextLook = DateTime.UtcNow.AddSeconds(12);
    }

    public void ActionCompleted()
    {
        _sleepTimer.Stop();
        _timedAction = null;
        Schedule(TimeSpan.FromSeconds(3));
    }

    public void StartHomeSleep()
    {
        if (_disposed) return;
        StopTimers();
        _suspended = false;
        if (!_stateMachine.TryBeginUserSleeping()) return;
        var settings = _settings();
        _nightSleep = _stateMachine.AutoBehaviorEnabled && settings.NightSleepEnabled &&
            CompanionPolicy.IsSleepTime(DateTime.Now.Hour, settings.NightSleepStartHour, settings.NightSleepEndHour);
        if (_stateMachine.AutoBehaviorEnabled) _contextTimer.Start();
        if (!_nightSleep) { _timedAction = PetState.Sleeping; _sleepTimer.Interval = TimeSpan.FromMinutes(1); _sleepTimer.Start(); }
    }

    public void PlayReminderAction()
    {
        if (!CanSchedule || !_settings().NaturalBehaviorsEnabled) return;
        if (!_stateMachine.TryBeginNaturalAction(PetState.Stretching)) return;
        _decisionTimer.Stop();
        _timedAction = PetState.Stretching;
        _sleepTimer.Interval = _settings().EnableAnimations ?
            _window.ExpectedAnimationDuration(PetState.Stretching) + TimeSpan.FromSeconds(1) : TimeSpan.FromSeconds(2.5);
        _sleepTimer.Start();
    }

    private bool ObservePresence(TimeSpan idle)
    {
        var now = _session.Elapsed;
        _life.ObserveInput(now, idle);
        return CanSchedule && !_window.InTransition && RequestLife(_life.Welcome(now));
    }

    private void OnContext(object? sender, EventArgs e)
    {
        if (_disposed || _suspended || !_stateMachine.IsVisible || !_stateMachine.AutoBehaviorEnabled) return;
        var settings = _settings();
        var hasCursor = NativeWindowService.TryGetCursorPosition(out var cursor);
        var moved = hasCursor && _lastCursor.HasValue && (cursor - _lastCursor.Value).Length > 3;
        if (hasCursor) _lastCursor = cursor;
        var night = settings.NightSleepEnabled && CompanionPolicy.IsSleepTime(DateTime.Now.Hour,
            settings.NightSleepStartHour, settings.NightSleepEndHour);
        if (_nightSleep)
        {
            if (night && _stateMachine.State == PetState.Sleeping) return;
            _nightSleep = false;
            _stateMachine.CompleteSleeping();
            Schedule(TimeSpan.FromSeconds(3));
        }
        if (night && DateTime.UtcNow >= _wakeUntil && CanSchedule && settings.HomeEnabled && HomeSleepRequested is not null)
        {
            HomeSleepRequested.Invoke();
            return;
        }
        if (night && DateTime.UtcNow >= _wakeUntil && CanSchedule &&
            _stateMachine.TryBeginNaturalAction(PetState.Sleeping))
        {
            _decisionTimer.Stop();
            _sleepTimer.Stop();
            _timedAction = null;
            _nightSleep = true;
            SpeechRequested?.Invoke("夜深啦，我先睡一会儿。摸摸头就能叫醒我～");
            return;
        }
        if (!night && settings.ProactiveEnabled && settings.NaturalBehaviorsEnabled && settings.EnableAnimations &&
            NativeWindowService.InputIdleTime() is { } idle && ObservePresence(idle)) return;
        if (!CanSchedule || night || _window.InTransition || !settings.CursorTrackingEnabled ||
            DateTime.UtcNow < _nextLook || !hasCursor) return;
        if (!moved) return;
        var local = _window.PointFromScreen(cursor);
        var direction = CompanionPolicy.LookDirection(new(_window.Width / 2, _window.Height / 2), new(local.X, local.Y));
        if (direction is not { } action || !_stateMachine.TryBeginNaturalAction(action)) return;
        _decisionTimer.Stop();
        _timedAction = action;
        _sleepTimer.Interval = settings.EnableAnimations && _window.HasSingleGlance(action)
            ? _window.ExpectedAnimationDuration(action) + TimeSpan.FromSeconds(1)
            : TimeSpan.FromSeconds(2);
        _sleepTimer.Start();
        _nextLook = DateTime.UtcNow + PersonalityPolicy.LookCooldown(settings.PetPersonality);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopTimers();
        _decisionTimer.Tick -= OnDecision;
        _sleepTimer.Tick -= OnSleep;
        _contextTimer.Tick -= OnContext;
        SpeechRequested = null;
        LifeRequested = null;
    }
}
