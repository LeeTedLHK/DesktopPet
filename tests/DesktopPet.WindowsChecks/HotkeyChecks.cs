using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using DesktopPet.Controllers;
using DesktopPet.Services;
using DesktopPet.Views;

internal static class HotkeyChecks
{
    public static int Run(PetController controller, PetWindow pet, AppLogger logger,
        Action<bool, string> check, Action<int> pump)
    {
        var shortcuts = new[] { (Id: 1, Key: 0x50u, Label: "Ctrl+Alt+P"), (Id: 2, Key: 0x4Du, Label: "Ctrl+Alt+M") };
        var available = new HashSet<int>();
        foreach (var shortcut in shortcuts)
        {
            if (RegisterHotKey(IntPtr.Zero, 77, 0x4003, shortcut.Key))
            { available.Add(shortcut.Id); UnregisterHotKey(IntPtr.Zero, 77); }
            else
            {
                var error = Marshal.GetLastPInvokeError();
                check(error == 1409, $"native shortcut probe reports an existing owner for {shortcut.Label} (error {error})");
            }
        }
        controller.ApplySettings(controller.Settings with { ClickThrough = false });
        controller.ShowPet();
        using var hotkeys = new GlobalHotkeyService(controller.ToggleVisibility, controller.ToggleClickThrough, logger);
        hotkeys.SetEnabled(true);
        var registered = (HashSet<int>)typeof(GlobalHotkeyService).GetField("_registered", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(hotkeys)!;
        check(registered.SetEquals(available), "global hotkeys register every available shortcut");
        foreach (var shortcut in shortcuts.Where(shortcut => !available.Contains(shortcut.Id)))
        {
            check(hotkeys.Status.Contains(shortcut.Label) && hotkeys.Status.Contains("失败"), "existing shortcut conflicts are visible");
            Console.WriteLine($"SKIP: successful native registration of {shortcut.Label}; another application owns it (1409)");
        }
        var source = (HwndSource)typeof(GlobalHotkeyService).GetField("_source", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(hotkeys)!;
        check(PostMessage(source.Handle, 0x0312, new IntPtr(1), IntPtr.Zero), "visibility shortcut message is posted"); pump(100);
        check(controller.WantsPetVisible == !available.Contains(1) && pet.IsVisible == !available.Contains(1),
            available.Contains(1) ? "WM_HOTKEY hides pet" : "unregistered visibility shortcut is ignored");
        if (available.Contains(1))
        {
            check(PostMessage(source.Handle, 0x0312, new IntPtr(1), IntPtr.Zero), "second visibility shortcut message is posted"); pump(100);
            check(controller.WantsPetVisible && pet.IsVisible, "WM_HOTKEY shows pet");
        }
        check(PostMessage(source.Handle, 0x0312, new IntPtr(2), IntPtr.Zero), "click-through shortcut message is posted"); pump(100);
        check(controller.Settings.ClickThrough == available.Contains(2),
            available.Contains(2) ? "WM_HOTKEY toggles click-through" : "unregistered click-through shortcut is ignored");
        hotkeys.SetEnabled(false);
        var freeShortcut = shortcuts.FirstOrDefault(shortcut => available.Contains(shortcut.Id));
        if (freeShortcut.Key != 0)
        {
            var reserved = RegisterHotKey(IntPtr.Zero, 77, 0x4003, freeShortcut.Key);
            check(reserved, "disabling releases native shortcut");
            try
            {
                hotkeys.SetEnabled(true);
                check(hotkeys.Status.Contains(freeShortcut.Label) && hotkeys.Status.Contains("失败"), "hotkey conflicts are visible");
            }
            finally { if (reserved) UnregisterHotKey(IntPtr.Zero, 77); hotkeys.SetEnabled(false); }
        }
        return shortcuts.Length - available.Count;
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr window, int id);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool PostMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
}
