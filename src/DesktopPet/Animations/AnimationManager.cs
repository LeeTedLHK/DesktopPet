using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DesktopPet.Models;
using DesktopPet.Services;
using System.Text.Json;

namespace DesktopPet.Animations;

public sealed class AnimationManager : IDisposable
{
    private readonly Action<ImageSource> _setFrame;
    private readonly BitmapSource _fallbackSource;
    private readonly AppLogger _logger;
    private readonly Func<double> _speedMultiplier;
    private readonly Func<bool> _powerSavingEnabled;
    private readonly DispatcherTimer _timer;
    private readonly IReadOnlyDictionary<AnimationKind, AnimationClip> _clips;
    private readonly Dictionary<string, BitmapSource?> _imageCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<BitmapSource, BitmapSource> _reflections = new();
    private readonly Dictionary<AnimationKind, PetPoint[]> _mouthAnchors = new();
    private AnimationClip? _currentClip;
    private AnimationKind _currentKind;
    private int _frameIndex;
    private readonly PresentationClock _presentation;
    private double _phase;
    private bool _travelControlled;
    private bool _hasCurrentClip;
    private bool _facingRight;
    private bool HasRightIdle => !_clips[AnimationKind.IdleRight].IsFallback;
    private AnimationKind _requestedKind;
    private bool _hasRequest;
    private bool _requestedPlay;
    private AnimationKind? _pendingTarget;
    private bool _disposed;

    public AnimationManager(Dispatcher dispatcher, Action<ImageSource> setFrame,
        string assetRoot, BitmapSource fallbackSource, AppLogger logger,
        Func<double> speedMultiplier, Func<bool>? powerSavingEnabled = null)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(setFrame);
        ArgumentNullException.ThrowIfNull(fallbackSource);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(speedMultiplier);

        _setFrame = setFrame;
        _fallbackSource = fallbackSource;
        _logger = logger;
        _speedMultiplier = speedMultiplier;
        _powerSavingEnabled = powerSavingEnabled ?? (() => false);
        _imageCache["<fallback>"] = fallbackSource;
        _clips = LoadClips(assetRoot);
        LoadMouthAnchors(assetRoot);
        _timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher);
        _timer.Tick += OnTick;
        _presentation = new PresentationClock(OnPresentation);
    }

    public event Action<AnimationKind>? PlaybackCompleted;

    public bool FacingLeft => !_facingRight;

    public bool IsTurningForWalk =>
        _pendingTarget is AnimationKind.WalkLeft or AnimationKind.WalkRight &&
        _currentKind is AnimationKind.TurnLeft or AnimationKind.TurnRight;

    // The first half of a start shifts weight before the leading paw lifts.
    public bool HoldsWalkPosition => IsTurningForWalk ||
        _pendingTarget is AnimationKind.WalkLeft or AnimationKind.WalkRight &&
        _currentKind is AnimationKind.StartLeft or AnimationKind.StartRight &&
        _currentClip is { } start && _frameIndex < start.Frames.Count / 2;

    public bool HasPose(PetState state) => !_clips[AnimationDefinition.ForState(state)].IsFallback;
    public bool InTransition => _pendingTarget is not null;

    public bool PlaysOnce(PetState state) =>
        _clips[ResolvePose(AnimationDefinition.ForState(state))].Playback == AnimationPlayback.Once;

    public TimeSpan ExpectedDuration(PetState state)
    {
        var kind = ResolvePose(AnimationDefinition.ForState(state));
        if (!_clips.TryGetValue(kind, out var clip)) return TimeSpan.Zero;
        return TimeSpan.FromSeconds(clip.Frames.Count / clip.FramesPerSecond / PlaybackSpeed());
    }

    private double PlaybackSpeed()
    {
        var multiplier = _speedMultiplier();
        return double.IsFinite(multiplier) ? Math.Clamp(multiplier, 0.25, 3) : 1;
    }

    private bool MirrorCurrent => _facingRight && HasRightIdle && _currentClip?.MirrorWithFacing == true;

    private AnimationKind ResolvePose(AnimationKind kind)
    {
        if (!_facingRight || !HasRightIdle) return kind;
        if (kind == AnimationKind.Idle) return AnimationKind.IdleRight;
        // A mirrored head turn must still follow the cursor in screen coordinates.
        if (kind is AnimationKind.LookLeft or AnimationKind.LookRight &&
            _clips[AnimationKind.LookLeft].MirrorWithFacing && _clips[AnimationKind.LookRight].MirrorWithFacing)
            return kind == AnimationKind.LookLeft ? AnimationKind.LookRight : AnimationKind.LookLeft;
        return kind;
    }

    public BitmapSource ReferenceSource
    {
        get
        {
            if (_clips.TryGetValue(AnimationKind.Idle, out var idle))
            {
                foreach (var frame in idle.Frames)
                {
                    var source = GetImage(frame.Path);
                    if (source is not null) return source;
                }
            }

            return _fallbackSource;
        }
    }

    public void SetState(PetState state, bool visible, bool enabled)
    {
        if (_disposed) return;
        var shouldPlay = visible && enabled && state != PetState.Paused;
        var kind = AnimationDefinition.ForState(state);
        var previous = _requestedKind;
        var idleFacingLeft = HasRightIdle ? !_facingRight : (bool?)null;
        if (MovementTransitions.IsMovement(kind)) _facingRight = !MovementTransitions.IsLeft(kind);
        var sameRequest = _hasRequest && kind == previous;
        var previousPlay = _requestedPlay;
        _hasRequest = true;
        _requestedKind = kind;
        _requestedPlay = shouldPlay;

        if (!visible || !enabled)
        {
            _pendingTarget = null;
            StopPlayback();
            if (!_hasCurrentClip || _currentKind != kind) SelectClip(kind);
            return;
        }

        // Repeated world ticks must not restart a presentation join. A changed
        // request replaces its destination; hiding and disabling always clear it.
        if (sameRequest && _pendingTarget == kind)
        {
            ConfigureTimer();
            return;
        }

        // Use the same down/up poses for actual sleep. A wake-up partway down retraces
        // only the poses already shown, including when a short nap ends at slow speed.
        if (!sameRequest && shouldPlay && _clips[AnimationKind.LieDown].SleepTransition is { } down &&
            !_clips[AnimationKind.Sleep].IsFallback)
        {
            if (kind == AnimationKind.Sleep && previous == AnimationKind.Idle)
            {
                _pendingTarget = kind;
                BeginClip(AnimationKind.LieDown, down, 0);
                ConfigureTimer();
                return;
            }
            if (kind == AnimationKind.Idle && previous == AnimationKind.Sleep)
            {
                var depth = _currentKind == AnimationKind.LieDown ? Math.Min(_frameIndex, down.RestDepth) : down.RestDepth;
                _pendingTarget = kind;
                BeginClip(AnimationKind.LieDown, down, down.Frames.Count - 1 - depth);
                ConfigureTimer();
                return;
            }
        }

        // A cursor can come to rest while the dog is facing the camera.
        // Keep the angle and change only what happens after the pivot.
        if (_pendingTarget is AnimationKind.WalkLeft or AnimationKind.WalkRight or AnimationKind.Idle &&
            _currentKind is AnimationKind.TurnLeft or AnimationKind.TurnRight &&
            (kind == AnimationKind.Idle ||
             (_currentKind, kind) is (AnimationKind.TurnLeft, AnimationKind.WalkLeft)
                 or (AnimationKind.TurnRight, AnimationKind.WalkRight)))
        {
            _pendingTarget = kind;
            return;
        }

        var transition = !sameRequest && _hasCurrentClip && (previousPlay || shouldPlay)
            ? MovementTransitions.ForChange(previous, kind, idleFacingLeft) : null;
        if (previous == AnimationKind.Idle && transition is { } pivot && _clips[pivot].IsFallback)
            transition = MovementTransitions.ForChange(previous, kind);
        _pendingTarget = null;
        if (transition is { } join && _clips.TryGetValue(join, out var authored) &&
            !authored.IsFallback && authored.Frames.Any(frame => GetImage(frame.Path) is not null))
        {
            // The matching start/stop and left/right pivot sequences run in reverse.
            var reverse = (_currentKind, join) is (AnimationKind.TurnLeft, AnimationKind.TurnRight)
                or (AnimationKind.TurnRight, AnimationKind.TurnLeft)
                or (AnimationKind.StartLeft, AnimationKind.StopLeft)
                or (AnimationKind.StartRight, AnimationKind.StopRight)
                or (AnimationKind.StopLeft, AnimationKind.StartLeft)
                or (AnimationKind.StopRight, AnimationKind.StartRight);
            var entry = reverse && _currentClip?.Frames.Count == authored.Frames.Count
                ? authored.Frames.Count - 1 - _frameIndex : 0;
            _pendingTarget = kind;
            SelectClip(join, entry);
            ConfigureTimer();
            return;
        }

        if (kind == AnimationKind.LieDown && _clips[kind].SleepTransition is { } sleep &&
            ReferenceEquals(_currentClip, sleep))
        {
            // An explicit rest can interrupt waking up. Join at the closest open-eyed pose.
            var depth = Math.Min(_frameIndex, sleep.Frames.Count - 1 - _frameIndex);
            SelectClip(kind, Math.Min(depth, _clips[kind].RestDepth));
        }
        else if (!_hasCurrentClip || _currentKind != kind) SelectClip(kind);
        if (shouldPlay) ConfigureTimer(); else StopPlayback();
    }

    private void SelectClip(AnimationKind kind, int entry = 0)
    {
        if (!_clips.TryGetValue(ResolvePose(kind), out var clip))
        {
            _logger.Info($"Animation clip '{kind}' was not loaded; using the fallback image.");
            clip = AnimationDefinition.CreateClip(kind, [], isFallback: true);
        }
        BeginClip(kind, clip, entry);
    }

    private void BeginClip(AnimationKind kind, AnimationClip clip, int entry)
    {
        StopPlayback();
        _phase = 0;
        _currentKind = kind; _currentClip = clip; _frameIndex = entry; _hasCurrentClip = true;
        ShowCurrentFrame();
    }

    public void PauseForMenu()
    {
        // Keep the displayed pose, the unfinished transition and fractional
        // progress. Hiding the pet, in contrast, clears the destination.
        _requestedPlay = false;
        _timer.Stop();
        _presentation.Stop();
    }

    public void Stop(bool showStableFrame = true)
    {
        if (_disposed) return;
        _pendingTarget = null;
        _requestedPlay = false;
        StopPlayback();
        if (showStableFrame) ShowCurrentFrame();
    }

    public void RefreshSpeed()
    {
        if (_disposed || !_timer.IsEnabled) return;
        ConfigureTimer();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopPlayback();
        _timer.Tick -= OnTick;
        PlaybackCompleted = null;
        _imageCache.Clear();
        _reflections.Clear();
    }

    private IReadOnlyDictionary<AnimationKind, AnimationClip> LoadClips(string assetRoot)
    {
        try
        {
            return new AnimationLoader(assetRoot, message => _logger.Info(message)).Load();
        }
        catch (Exception error)
        {
            _logger.Error("Animations could not be loaded; using the default image.", error);
            return Enum.GetValues<AnimationKind>()
                .ToDictionary(kind => kind,
                    kind => AnimationDefinition.CreateClip(kind, [], isFallback: true));
        }
    }

    private void StopPlayback()
    {
        _timer.Stop();
        _presentation.Stop();
        _travelControlled = false;
    }

    private void OnPresentation(double seconds)
    {
        if (_currentClip is null) return;
        if (_pendingTarget is null && _currentClip.Playback == AnimationPlayback.Loop)
        {
            AdvancePhase(_currentClip, seconds);
            return;
        }
        // Keep the fraction across refreshes, but show every distinct transition
        // pose even if rendering was blocked for more than one pose interval.
        _phase += Math.Min(1, seconds * _currentClip.FramesPerSecond * PlaybackSpeed());
        if (_phase < 1) return;
        _phase -= 1;
        AdvanceFrame();
    }

    public void AdvanceWalk(double distance, double seconds, double scale)
    {
        if (_disposed || !_requestedPlay || _presentation.IsRunning || _currentClip is not { IsFallback: false } clip ||
            _currentKind is not (AnimationKind.WalkLeft or AnimationKind.WalkRight) || clip.Frames.Count < 2) return;
        if (!_travelControlled)
        {
            _timer.Stop();
            _phase = _frameIndex;
            _travelControlled = true;
        }
        AdvancePhase(clip, WalkMotion.AnimationSeconds(distance, seconds, scale, clip.MaxWalkRate));
    }

    private void AdvancePhase(AnimationClip clip, double seconds)
    {
        _phase = (_phase + seconds * clip.FramesPerSecond * PlaybackSpeed()) % clip.Frames.Count;
        var index = (int)_phase;
        if (index == _frameIndex) return;
        _frameIndex = index;
        ShowCurrentFrame();
    }

    private void ConfigureTimer()
    {
        if (_travelControlled) return;
        if (_currentClip is null)
        {
            _timer.Stop();
            return;
        }

        if (_currentClip.Frames.Count == 0)
        {
            _timer.Stop();
            if (_currentClip.Playback == AnimationPlayback.Once)
            {
                FinishCurrentClip();
            }
            return;
        }

        if (_currentClip.Frames.Count == 1 && _currentClip.Playback == AnimationPlayback.Loop)
        {
            _timer.Stop();
            return;
        }

        if (_currentKind is AnimationKind.Sit or AnimationKind.LieDown or AnimationKind.Wag or AnimationKind.Tilt or AnimationKind.Blink ||
            _pendingTarget is AnimationKind.WalkLeft or AnimationKind.WalkRight or AnimationKind.Idle ||
            _currentKind is AnimationKind.WalkLeft or AnimationKind.WalkRight && _currentClip.FramesPerSecond > 15)
        {
            _presentation.Start();
            return;
        }

        var interval = TimeSpan.FromTicks(Math.Max(1,
            (long)(_currentClip.FrameInterval.Ticks / PlaybackSpeed())));
        if (_powerSavingEnabled() && _currentClip.Playback == AnimationPlayback.Loop)
        {
            var minimum = _currentKind switch
            {
                AnimationKind.Idle => TimeSpan.FromMilliseconds(250),
                AnimationKind.Sleep => TimeSpan.FromMilliseconds(500),
                _ => TimeSpan.Zero,
            };
            if (interval < minimum) interval = minimum;
        }
        if (interval < TimeSpan.FromMilliseconds(15)) interval = TimeSpan.FromMilliseconds(15);
        if (_timer.Interval != interval) _timer.Interval = interval;
        _timer.Start();
    }

    private void OnTick(object? sender, EventArgs e) => AdvanceFrame();

    private void AdvanceFrame()
    {
        if (_disposed || _currentClip is null || _currentClip.Frames.Count == 0)
        {
            _timer.Stop();
            return;
        }

        if (_currentClip.Playback == AnimationPlayback.Once &&
            (_frameIndex >= _currentClip.Frames.Count - 1 ||
             _pendingTarget == AnimationKind.Sleep && _frameIndex >= _currentClip.RestDepth))
        {
            StopPlayback();
            FinishCurrentClip();
            return;
        }

        _frameIndex++;
        if (_frameIndex >= _currentClip.Frames.Count)
        {
            _frameIndex = 0;
        }
        ShowCurrentFrame();
    }

    private void FinishCurrentClip()
    {
        if (_pendingTarget is { } target)
        {
            if (target == AnimationKind.Idle && _currentKind is AnimationKind.TurnLeft or AnimationKind.TurnRight)
            {
                var stop = FacingLeft ? AnimationKind.StopLeft : AnimationKind.StopRight;
                if (!_clips[stop].IsFallback && _clips[stop].Frames.Count != 0)
                {
                    SelectClip(stop);
                    ConfigureTimer();
                    return;
                }
            }
            _pendingTarget = null;
            SelectClip(target);
            if (_requestedPlay) ConfigureTimer();
            return;
        }
        if (_currentClip is not null) PlaybackCompleted?.Invoke(_currentKind);
    }

    public AnimationKind CurrentKind => _currentKind;
    public int CurrentFrameIndex => _frameIndex;
    public void SetPoseProgress(double progress)
    {
        if (_disposed || !_requestedPlay || _pendingTarget is not null || _currentClip is null || _currentClip.Frames.Count == 0 ||
            !double.IsFinite(progress) || _currentKind is not (AnimationKind.JumpLeft or AnimationKind.JumpRight or
                AnimationKind.PickupLeft or AnimationKind.PickupRight or AnimationKind.DropLeft or AnimationKind.DropRight or AnimationKind.Happy)) return;
        _timer.Stop();
        var frame = Math.Min(_currentClip.Frames.Count - 1, (int)(Math.Clamp(progress, 0, 1) * _currentClip.Frames.Count));
        if (frame == _frameIndex) return;
        _frameIndex = frame;
        ShowCurrentFrame();
    }
    public PetPoint CurrentMouthAnchor
    {
        get
        {
            if (_currentClip is { IsFallback: false } clip && _mouthAnchors.TryGetValue(clip.Kind, out var anchors) &&
                _frameIndex < clip.Frames.Count)
            {
                var point = anchors[clip.Frames[_frameIndex].Index];
                return MirrorCurrent ? new(1 - point.X, point.Y) : point;
            }
            if (_requestedKind == AnimationKind.Feeding) return new(MirrorCurrent ? .70 : .30, .55);
            return new(_requestedKind.ToString().EndsWith("Left", StringComparison.Ordinal) ? .22 : .78, .46);
        }
    }

    private void LoadMouthAnchors(string assetRoot)
    {
        var path = Path.Combine(assetRoot, "mouth-anchors.json");
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > 128 * 1024) return;
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("actions", out var actions) || actions.ValueKind != JsonValueKind.Object) return;
            foreach (var action in actions.EnumerateObject())
            {
                if (!Enum.TryParse<AnimationKind>(action.Name, out var kind) || action.Value.ValueKind != JsonValueKind.Array ||
                    !_clips.TryGetValue(kind, out var clip) || clip.Frames.Count == 0) continue;
                // A repeated pose still has only one authored mouth position.
                var sourceCount = clip.Frames.Max(frame => frame.Index) + 1;
                if (action.Value.GetArrayLength() != sourceCount) continue;
                var anchors = new List<PetPoint>();
                foreach (var frame in action.Value.EnumerateArray())
                {
                    if (frame.ValueKind != JsonValueKind.Object ||
                        !frame.TryGetProperty("x", out var x) || !frame.TryGetProperty("y", out var y) ||
                        x.ValueKind != JsonValueKind.Number || y.ValueKind != JsonValueKind.Number ||
                        !x.TryGetDouble(out var px) || !y.TryGetDouble(out var py) ||
                        !double.IsFinite(px) || !double.IsFinite(py) || px < 0 || px > 1 || py < 0 || py > 1) break;
                    anchors.Add(new(px, py));
                }
                if (anchors.Count == sourceCount)
                    _mouthAnchors[kind] = anchors.ToArray();
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        { _logger.Info($"Optional mouth anchors unavailable: {error.Message}"); }
    }

    private void ShowCurrentFrame()
    {
        if (_currentClip is null || _currentClip.Frames.Count == 0)
        {
            _setFrame(_fallbackSource);
            return;
        }

        var frameIndex = Math.Clamp(_frameIndex, 0, _currentClip.Frames.Count - 1);
        var source = GetImage(_currentClip.Frames[frameIndex].Path) ?? _fallbackSource;
        if (MirrorCurrent && !ReferenceEquals(source, _fallbackSource))
        {
            // Keep the photo, hit-test mask and rendered image in the same coordinates.
            if (!_reflections.TryGetValue(source, out var reflected))
            {
                reflected = new TransformedBitmap(source, new ScaleTransform(-1, 1));
                reflected.Freeze();
                _reflections.Add(source, reflected);
            }
            source = reflected;
        }
        _setFrame(source);
    }

    private BitmapSource? GetImage(string path)
    {
        var normalizedPath = Path.GetFullPath(path);
        if (_imageCache.TryGetValue(normalizedPath, out var cached)) return cached;

        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.UriSource = new Uri(normalizedPath, UriKind.Absolute);
            bitmap.EndInit();
            bitmap.Freeze();
            _imageCache[normalizedPath] = bitmap;
            return bitmap;
        }
        catch (Exception error)
        {
            _logger.Error($"Animation frame could not be decoded: {normalizedPath}", error);
            _imageCache[normalizedPath] = null;
            return null;
        }
    }
}
