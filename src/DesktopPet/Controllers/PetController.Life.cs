using DesktopPet.Behaviors;
using DesktopPet.Models;
using DesktopPet.Services;

namespace DesktopPet.Controllers;

public sealed partial class PetController
{
    private bool _automaticLife;
    private bool PlayingGesture => _interaction is { } pose && PetStateMachine.IsGesture(pose);

    private void BindLifeMenu()
    {
        _window.SitItem.Click += (_, _) => PreviewLife(LifeAction.Sit);
        _window.LieItem.Click += (_, _) => PreviewLife(LifeAction.Lie);
        _window.WagItem.Click += (_, _) => PreviewLife(LifeAction.Wag);
        _window.TiltItem.Click += (_, _) => PreviewLife(LifeAction.Tilt);
        _window.BlinkItem.Click += (_, _) => PreviewLife(LifeAction.Blink);
        _window.CuddleItem.Click += (_, _) => PreviewLife(LifeAction.Cuddle);
        _window.InviteItem.Click += (_, _) => PreviewLife(LifeAction.Invite);
        _window.WelcomeItem.Click += (_, _) => PreviewLife(LifeAction.Welcome);
    }

    private void RefreshLifeMenu()
    {
        _window.LifeMenu.IsEnabled = Settings.EnableAnimations;
        _window.SitItem.IsEnabled = _window.HasPose(PetState.Sitting);
        _window.LieItem.IsEnabled = _window.HasPose(PetState.LyingDown);
        _window.BlinkItem.IsEnabled = _window.HasPose(PetState.Blinking);
        _window.TiltItem.IsEnabled = _window.CuddleItem.IsEnabled = _window.HasPose(PetState.Tilting);
        _window.WagItem.IsEnabled = _window.WelcomeItem.IsEnabled = _window.HasPose(PetState.Wagging);
        _window.InviteItem.IsEnabled = Settings.ToysEnabled && _window.WagItem.IsEnabled;
    }

    public void PreviewLife(LifeAction action)
    {
        if (_disposed || !_state.IsVisible || _state.State == PetState.Dragging || !Settings.EnableAnimations) return;
        _behavior.NoteContact();
        if (!StartLife(action, automatic: false))
        {
            Say("这里有点挤，或当前皮肤缺少这个动作～");
            ResumeBehavior(TimeSpan.FromSeconds(3));
        }
    }

    private bool StartLife(LifeAction action, bool automatic)
    {
        if (automatic && (_disposed || _quietFocusActive || IsPlaying || _interaction is not null ||
            _menuOpen || _trayMenuOpen || _pointerOrigin is not null || _state.State != PetState.Idle)) return false;
        var pose = action switch
        {
            LifeAction.Sit => PetState.Sitting,
            LifeAction.Lie => PetState.LyingDown,
            LifeAction.Blink => PetState.Blinking,
            LifeAction.Cuddle or LifeAction.Hungry or LifeAction.Tilt => PetState.Tilting,
            _ => PetState.Wagging
        };
        if (!_window.HasPose(pose)) return false;
        if (!automatic)
        {
            PrepareWorldAction();
            _behavior.DelayNightSleep();
        }
        if (action is LifeAction.Invite or LifeAction.Cuddle or LifeAction.Welcome)
        {
            PetPoint? cursor = null;
            if (Settings.CursorTrackingEnabled && NativeWindowService.TryGetCursorPosition(out var pixels))
            {
                var point = _screen.CurrentMonitor.ToDip(new(pixels.X, pixels.Y));
                var bounds = _screen.WorkArea;
                if (point.X >= bounds.Left && point.X < bounds.Right && point.Y >= bounds.Top && point.Y < bounds.Bottom)
                    cursor = point;
            }
            if (automatic && cursor is null && action is LifeAction.Cuddle or LifeAction.Invite) return false;
            if (!_world.StartVisit(action, cursor)) return false;
            // The world owns the walking state from here until its final gesture.
            _behavior.PauseScheduling();
            _automaticLife = automatic;
            PausePlayForMenu();
            SetPlayStatus(action switch
            {
                LifeAction.Invite => "叼球来找你",
                LifeAction.Welcome => "来迎接你啦",
                _ => "过来蹭蹭你"
            });
            return true;
        }

        if (!PlayGesture(pose)) return false;
        _automaticLife = automatic;
        if (action == LifeAction.Hungry) Say("肚子咕噜咕噜，想吃点东西啦～");
        return true;
    }

    private void OnOfferReady()
    {
        Say("陪我玩一球吧！点我就能抛球～");
        SetPlayStatus("小球送到啦，点击小狗就能抛球");
    }

    private void OnVisitCompleted(LifeAction action)
    {
        ScheduleSave();
        SetPlayStatus("陪伴结束，随时可以再来～");
        if (action == LifeAction.Cuddle) Say("凑近一点，摸摸我吧～");
        if (action == LifeAction.Welcome) Say("你回来啦！我一直在这儿～");
        if (!PlayGesture(action == LifeAction.Cuddle ? PetState.Tilting : PetState.Wagging))
            ResumeBehavior(TimeSpan.FromSeconds(3));
    }

    private bool PlayGesture(PetState pose)
    {
        _behavior.Suspend();
        if (!_state.TryBeginInteraction(pose)) return false;
        _interaction = pose;
        RefreshGesturePlayback();
        return true;
    }

    private void RefreshGesturePlayback()
    {
        if (_interaction is not { } pose) return;
        _interactionTimer.Stop();
        if (_menuOpen || _trayMenuOpen)
        {
            _window.PauseAnimationForMenu();
            return;
        }
        _window.UpdateAnimation(pose, true);
        _interactionTimer.Interval = _window.ExpectedAnimationDuration(pose) + TimeSpan.FromSeconds(1);
        _interactionTimer.Start();
    }

    private void StopLife()
    {
        if (_world.IsVisiting) CancelPlay();
        if (_interaction is { } action && PetStateMachine.IsGesture(action))
        {
            _interactionTimer.Stop();
            _interaction = null;
            _state.CompleteTemporaryAction(action);
        }
        _automaticLife = false;
    }
}
