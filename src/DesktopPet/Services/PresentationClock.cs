using System.Windows.Media;

namespace DesktopPet.Services;

/// <summary>Active only during motion. Duplicate layout passes share a presentation timestamp.</summary>
internal sealed class PresentationClock(Action<double> advance)
{
    private TimeSpan? _previous;
    public bool IsRunning { get; private set; }

    public void Start()
    {
        if (IsRunning) return;
        IsRunning = true;
        CompositionTarget.Rendering += OnRendering;
    }

    public void Stop()
    {
        if (!IsRunning) return;
        CompositionTarget.Rendering -= OnRendering;
        IsRunning = false;
        _previous = null;
    }

    private void OnRendering(object? sender, EventArgs args)
    {
        if (!IsRunning || args is not RenderingEventArgs render) return;
        var previous = _previous;
        _previous = render.RenderingTime;
        if (previous is null || render.RenderingTime <= previous.Value) return;
        advance((render.RenderingTime - previous.Value).TotalSeconds);
    }
}
