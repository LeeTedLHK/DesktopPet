namespace DesktopPet.Companions;

public enum FocusPhase { Stopped, Focus, Break, Completed }

public sealed class FocusTimer
{
    private readonly TimeProvider _timeProvider;
    private DateTimeOffset _deadline;
    private long _resumedAt;
    private TimeSpan _remaining;
    private TimeSpan _duration;
    private TimeSpan _breakDuration;
    public FocusPhase Phase { get; private set; }
    public bool IsPaused { get; private set; }
    public bool IsActive => Phase is FocusPhase.Focus or FocusPhase.Break;
    public TimeSpan Duration => IsActive ? _duration : TimeSpan.Zero;
    public DateTimeOffset? EstimatedEndUtc => IsActive && !IsPaused ? _deadline.ToUniversalTime() : null;

    public FocusTimer(TimeProvider? timeProvider = null) => _timeProvider = timeProvider ?? TimeProvider.System;

    public double Progress(DateTimeOffset now)
    {
        if (Phase == FocusPhase.Completed) return 1;
        if (!IsActive) return 0;
        return Math.Clamp(1d - Remaining(now).Ticks / (double)_duration.Ticks, 0, 1);
    }

    public void Start(DateTimeOffset now, int focusMinutes, int breakMinutes)
    {
        _resumedAt = _timeProvider.GetTimestamp();
        _duration = TimeSpan.FromMinutes(Math.Clamp(focusMinutes, 1, 120));
        _breakDuration = TimeSpan.FromMinutes(Math.Clamp(breakMinutes, 1, 60));
        _deadline = now + _duration;
        _remaining = _duration;
        Phase = FocusPhase.Focus;
        IsPaused = false;
    }
    public TimeSpan Remaining(DateTimeOffset now)
    {
        if (!IsActive) return TimeSpan.Zero;
        if (IsPaused) return _remaining;
        var remaining = _remaining - _timeProvider.GetElapsedTime(_resumedAt);
        // Wall time affects the estimate only; clock corrections cannot change elapsed work.
        _deadline = now + remaining;
        return TimeSpan.FromTicks(Math.Clamp(remaining.Ticks, 0, _duration.Ticks));
    }
    public FocusPhase? Tick(DateTimeOffset now)
    {
        if (!IsActive || IsPaused) return null;
        if (Remaining(now) > TimeSpan.Zero) return null;
        if (Phase == FocusPhase.Focus)
        {
            Phase = FocusPhase.Break;
            _duration = _breakDuration;
            _remaining = _duration;
            _resumedAt = _timeProvider.GetTimestamp();
            _deadline = now + _duration;
        }
        else Phase = FocusPhase.Completed;
        return Phase;
    }
    public FocusPhase? Pause(DateTimeOffset now)
    {
        var changed = Tick(now);
        if (IsActive && !IsPaused) { _remaining = Remaining(now); IsPaused = true; }
        return changed;
    }
    public void Resume(DateTimeOffset now)
    {
        if (!IsActive || !IsPaused) return;
        _resumedAt = _timeProvider.GetTimestamp();
        _deadline = now + _remaining;
        IsPaused = false;
    }
    public void Stop() { Phase = FocusPhase.Stopped; IsPaused = false; }
}
