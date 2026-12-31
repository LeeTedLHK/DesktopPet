using DesktopPet.Models;

namespace DesktopPet.Behaviors;

public enum LifeAction { Sit, Lie, Wag, Tilt, Blink, Hungry, Cuddle, Invite, Welcome }

/// <summary>All deadlines use elapsed session time. A failed or interrupted visit never earns care rewards.</summary>
public sealed class LifePlanner
{
    private TimeSpan _lastTouch;
    private TimeSpan _nextVisit;
    private TimeSpan _nextHunger;
    private TimeSpan _nextGreeting;
    private TimeSpan _welcomeUntil;
    private bool _away;
    private int _turn;
    private LifeAction? _lastPose;
    private TimeSpan _nextPose;

    public void ObserveInput(TimeSpan now, TimeSpan idle)
    {
        if (idle >= TimeSpan.FromMinutes(3)) _away = true;
        else if (_away)
        {
            _away = false;
            if (idle < TimeSpan.FromSeconds(5) && now >= _nextGreeting)
                _welcomeUntil = now + TimeSpan.FromSeconds(20);
        }
    }

    public LifeAction? Welcome(TimeSpan now) =>
        !_away && now < _welcomeUntil ? LifeAction.Welcome : null;

    public void Touched(TimeSpan now)
    {
        _away = false;
        _lastTouch = now;
        _turn = 0;
        _welcomeUntil = TimeSpan.Zero;
    }

    public void Started(LifeAction action, TimeSpan now)
    {
        _nextPose = now + TimeSpan.FromSeconds(12);
        _lastPose = action;
        if (action is LifeAction.Sit or LifeAction.Wag or LifeAction.Blink or LifeAction.Tilt) return;
        if (action == LifeAction.Welcome)
        {
            _welcomeUntil = TimeSpan.Zero;
            _nextGreeting = now + TimeSpan.FromMinutes(10);
        }
        if (action == LifeAction.Hungry) _nextHunger = now + TimeSpan.FromMinutes(30);
        if (action is LifeAction.Invite or LifeAction.Cuddle) _turn++;
        var next = now + TimeSpan.FromMinutes(action == LifeAction.Lie ? 1 : 4);
        if (next > _nextVisit) _nextVisit = next;
    }

    public LifeAction? IdlePose(TimeSpan now, Random random)
    {
        if (now < _nextPose) return null;
        var pose = random.Next(10) switch
        {
            0 or 1 => LifeAction.Sit, 2 => LifeAction.Lie, 3 or 4 => LifeAction.Wag,
            5 or 6 => LifeAction.Tilt, _ => LifeAction.Blink
        };
        return pose == _lastPose ? null : pose;
    }

    public LifeAction? Choose(TimeSpan now, AppSettings settings, PetProfile profile, bool nearOwner)
    {
        if (!settings.AutoBehaviorEnabled || !settings.ProactiveEnabled || !settings.EnableAnimations ||
            !settings.NaturalBehaviorsEnabled || now < _nextVisit) return null;
        var quiet = now - _lastTouch;
        if (settings.GrowthEnabled)
        {
            if (profile.Energy < 25) return LifeAction.Lie;
            if (profile.Fullness < 25)
                return !_away && now >= _nextHunger && quiet >= TimeSpan.FromSeconds(45)
                    ? LifeAction.Hungry : null;
        }
        var wait = settings.PetPersonality switch
        {
            PetPersonality.Clingy => 2, PetPersonality.Lively => 3, PetPersonality.Quiet => 8, _ => 4
        };
        if (quiet < TimeSpan.FromMinutes(wait)) return null;
        var visit = nearOwner && settings.CursorTrackingEnabled && !_away;
        if (!visit) return null;
        if (!settings.ToysEnabled || settings.GrowthEnabled && profile.Mood < 40)
            return LifeAction.Cuddle;
        var invite = _turn % 2 == 0;
        if (settings.PetPersonality == PetPersonality.Clingy) invite = !invite;
        return invite ? LifeAction.Invite : LifeAction.Cuddle;
    }
}
