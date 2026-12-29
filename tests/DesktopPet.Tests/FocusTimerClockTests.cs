using DesktopPet.Companions;

namespace DesktopPet.Tests;

public sealed class FocusTimerClockTests
{
    [Fact]
    public void ClockRollback_DoesNotFreezeElapsedFocusTime()
    {
        var startedAt = new DateTimeOffset(2026, 10, 11, 9, 0, 0, TimeSpan.FromHours(8));
        var clock = new ManualTimeProvider(startedAt);
        var timer = new FocusTimer(clock);
        timer.Start(startedAt, 25, 5);
        clock.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal(TimeSpan.FromMinutes(15), timer.Remaining(startedAt.AddMinutes(10)));

        // One real minute passed while the wall clock was corrected backwards by one hour.
        clock.Advance(TimeSpan.FromMinutes(1));
        clock.SetUtcNow(startedAt.AddMinutes(-49));
        Assert.Equal(TimeSpan.FromMinutes(14), timer.Remaining(startedAt.AddMinutes(-49)));
        Assert.Equal(startedAt.AddMinutes(-35).ToUniversalTime(), timer.EstimatedEndUtc);

        clock.Advance(TimeSpan.FromMinutes(14));
        Assert.Equal(FocusPhase.Break, timer.Tick(clock.GetUtcNow()));
        Assert.Null(timer.Tick(clock.GetUtcNow()));
        Assert.Equal(TimeSpan.FromMinutes(5), timer.Remaining(clock.GetUtcNow()));
    }

    [Fact]
    public void WallClockJumpForward_OnlyChangesEstimatedEnd()
    {
        var startedAt = new DateTimeOffset(2026, 10, 11, 9, 0, 0, TimeSpan.FromHours(8));
        var clock = new ManualTimeProvider(startedAt);
        var timer = new FocusTimer(clock);
        timer.Start(startedAt, 25, 5);
        clock.Advance(TimeSpan.FromMinutes(2));
        clock.SetUtcNow(startedAt.AddHours(3));

        Assert.Null(timer.Tick(clock.GetUtcNow()));
        Assert.Equal(TimeSpan.FromMinutes(23), timer.Remaining(clock.GetUtcNow()));
        Assert.Equal(startedAt.AddHours(3).AddMinutes(23).ToUniversalTime(), timer.EstimatedEndUtc);
    }

    [Fact]
    public void PausedWallClockCorrection_DoesNotCountPausedTimeOrExtendRemainingWork()
    {
        var startedAt = new DateTimeOffset(2026, 10, 11, 9, 0, 0, TimeSpan.FromHours(8));
        var clock = new ManualTimeProvider(startedAt);
        var timer = new FocusTimer(clock);
        timer.Start(startedAt, 25, 5);
        clock.Advance(TimeSpan.FromMinutes(10));
        timer.Pause(clock.GetUtcNow());
        clock.Advance(TimeSpan.FromHours(1));
        clock.SetUtcNow(startedAt.AddHours(-1));
        Assert.Equal(TimeSpan.FromMinutes(15), timer.Remaining(clock.GetUtcNow()));
        Assert.Null(timer.EstimatedEndUtc);

        timer.Resume(clock.GetUtcNow());
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(TimeSpan.FromMinutes(14), timer.Remaining(clock.GetUtcNow()));
        Assert.Equal(.44, timer.Progress(clock.GetUtcNow()), 10);
    }
}
