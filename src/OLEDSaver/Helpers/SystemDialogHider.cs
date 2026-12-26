using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace OLEDSaver.Helpers;

/// <summary>
/// Hides Windows' own system dialogs, such as the firewall asking whether an app may
/// use the network, and shows them again unanswered.
/// </summary>
public sealed class SystemDialogHider
{
    private const string SystemDialogClass = "Shell_SystemDialog";
    private const int SW_HIDE = 0;
    private const int SW_SHOWNA = 8;
    private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;

    private readonly HashSet<IntPtr> _hidden = new();

    /// <summary>
    /// Hides every system dialog on the same monitor as one of <paramref name="windows"/>.
    /// Dialogs on other monitors are left alone.
    /// </summary>
    public void HideOver(IEnumerable<Window> windows)
    {
        // A dialog shows itself more than once while it opens. An already hidden one is
        // asked again, so that the request can be waiting when that happens.
        List<IntPtr> dialogs = FindDialogs().Where(dialog => IsWindowVisible(dialog) || HasHidden(dialog)).ToList();
        if (dialogs.Count == 0)
            return;

        HashSet<IntPtr> monitors = windows
            .Select(window => MonitorOf(new WindowInteropHelper(window).Handle))
            .ToHashSet();

        foreach (IntPtr dialog in dialogs.Where(dialog => monitors.Contains(MonitorOf(dialog))))
        {
            // Async, because the plain call waits for the dialog's process, and a hung
            // one would leave the blackout unable to come down.
            ShowWindowAsync(dialog, SW_HIDE);
            _hidden.Add(dialog);
        }
    }

    /// <summary>True when <paramref name="hwnd"/> is a dialog this instance has hidden and not yet restored.</summary>
    public bool HasHidden(IntPtr hwnd) => _hidden.Contains(hwnd);

    /// <summary>Shows the dialogs that were hidden and are still open, without giving them focus.</summary>
    public void Restore()
    {
        // Not looked up again: showing a dialog reorders the windows, and a search
        // running meanwhile can skip one. The call just fails for a dialog that is gone.
        foreach (IntPtr dialog in _hidden)
            ShowWindowAsync(dialog, SW_SHOWNA);

        _hidden.Clear();
    }

    // EnumWindows leaves these dialogs out; FindWindowEx does not.
    private static IEnumerable<IntPtr> FindDialogs()
    {
        IntPtr dialog = IntPtr.Zero;
        while ((dialog = FindWindowExW(IntPtr.Zero, dialog, SystemDialogClass, null)) != IntPtr.Zero)
            yield return dialog;
    }

    private static IntPtr MonitorOf(IntPtr hwnd) => MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowExW(IntPtr parent, IntPtr childAfter, string className, string? title);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint dwFlags);
}
