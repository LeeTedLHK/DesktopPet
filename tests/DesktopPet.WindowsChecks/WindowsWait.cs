using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;

internal static class WindowsWait
{
    public static void Until(Func<bool> condition, Action<int> pump, string description, int timeoutMilliseconds = 3000)
    {
        var elapsed = Stopwatch.StartNew();
        while (!condition())
        {
            if (elapsed.ElapsedMilliseconds >= timeoutMilliseconds)
                throw new TimeoutException("Timed out waiting for " + description);
            pump(10);
        }
    }

    public static void SetMenuOpen(ContextMenu menu, bool open, Action<int> pump)
    {
        if (menu.IsOpen == open) return;
        var dispatched = false;
        RoutedEventHandler observed = (_, _) => dispatched = true;
        if (open) menu.Opened += observed; else menu.Closed += observed;
        try
        {
            menu.IsOpen = open;
            Until(() => dispatched, pump, open ? "ContextMenu.Opened" : "ContextMenu.Closed");
        }
        finally
        {
            if (open) menu.Opened -= observed; else menu.Closed -= observed;
        }
    }
}
