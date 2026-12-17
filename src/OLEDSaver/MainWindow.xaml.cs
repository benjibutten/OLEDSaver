using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using OLEDSaver.Helpers;
using OLEDSaver.Input;
using OLEDSaver.Services;
using OLEDSaver.Updates;
using OLEDSaver.ViewModels;

using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MessageBox = System.Windows.MessageBox;

namespace OLEDSaver;

/// <summary>
/// The settings window, and the host for everything that has to live on a window
/// handle: the global hotkey, the raw-input sinks and the display-change
/// notification. It stays alive for the whole session — closing it only hides it
/// to the tray — so those registrations never have to move.
/// </summary>
public partial class MainWindow : Window
{
    private const int PrimaryId = 9100;
    private const int SecondaryId = 9101;

    private readonly MainViewModel _viewModel = new();
    private readonly HotkeyRegistrationController _primary = new(PrimaryId);
    private readonly HotkeyRegistrationController _secondary = new(SecondaryId);
    private readonly GamepadWatcher _gamepad;
    private readonly SteamGripWatcher _steamGrips;
    private readonly StartupRegistrySyncService _startupRegistrySyncService = new();
    private readonly StartupTaskService _startupTaskService = new();
    private readonly BlackoutController _blackoutController;
    private readonly IdleBlackoutWatcher _idleBlackoutWatcher;
    private readonly bool _startHiddenInTray;

    private HwndSource? _hwndSource;
    private System.Windows.Forms.NotifyIcon? _trayIcon;
    private System.Drawing.Icon? _trayIconImage;

    private bool _rawInputSinkRegistered;
    private bool _isExiting;
    private bool _isTornDown;

    public MainWindow()
        : this(startHiddenInTray: false)
    {
    }

    public MainWindow(bool startHiddenInTray)
    {
        _startHiddenInTray = startHiddenInTray;
        DataContext = _viewModel;
        InitializeComponent();

        VersionText.Text = AppVersion.DisplayText;

        _blackoutController = new BlackoutController(_viewModel, () => new WindowInteropHelper(this).Handle);
        _blackoutController.ActiveChanged += OnBlackoutActiveChanged;
        _gamepad = new GamepadWatcher(Dispatcher, OnGamepadPress, _viewModel.SetGamepadConnected);
        _steamGrips = new SteamGripWatcher(_viewModel.SetSteamConnected);

        _idleBlackoutWatcher = new IdleBlackoutWatcher(
            _viewModel,
            () => _blackoutController.Show(BlackoutTrigger.Idle),
            () => _blackoutController.IsActive);

        InitializeTrayIcon();
        SyncStartWithWindows();

        _viewModel.PropertyChanged += ViewModel_PropertyChanged;

        if (_startHiddenInTray)
            ShowInTaskbar = false;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(hwnd);
        _hwndSource?.AddHook(WndProc);

        // Fallback path for games that suppress WM_HOTKEY delivery while focused,
        // and the input source that dismisses the blackout even when something
        // stole focus from the overlay.
        _rawInputSinkRegistered = RawInputInterop.RegisterKeyboardSink(hwnd);

        ApplyHotkeys();
        _idleBlackoutWatcher.Sync();

        if (_startHiddenInTray)
            HideToTray();

        // Deferred to the first idle moment so it competes with nothing: the
        // overlays the blackout will reuse are built here rather than under the
        // hotkey, which is the difference between a blackout that appears at once
        // and one that visibly waits for WPF to create a window.
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => _blackoutController.Prewarm());
    }

    // ------------------------------------------------------------------ hotkey

    private void ApplyHotkeys()
    {
        if (_hwndSource == null || _isTornDown)
            return;

        HotkeyDefinition primary = _viewModel.Hotkey;
        HotkeyDefinition secondary = _viewModel.SecondaryHotkey;
        IReadOnlyList<uint> modifiers = RawInputInterop.GetPressedModifierVirtualKeys();
        _primary.Configure(this, primary, modifiers, RawInputInterop.IsKeyPressed(primary.VirtualKey));
        _secondary.Configure(this, secondary, modifiers, RawInputInterop.IsKeyPressed(secondary.VirtualKey));
        _viewModel.SetRegistrationState(_primary.IsRegistered, _secondary.IsRegistered);

        GamepadButtons both = primary.Buttons | secondary.Buttons;
        if ((both & HotkeyDefinition.XInputButtons) != 0)
            _gamepad.Start(primary.Buttons, secondary.Buttons);
        else
            _gamepad.Stop();

        if ((both & HotkeyDefinition.SteamGrips) != 0)
            _steamGrips.Start(_hwndSource.Handle, primary.Buttons, secondary.Buttons);
        else
            _steamGrips.Stop();
    }

    private void SuspendHotkeys()
    {
        _primary.Unregister(this);
        _secondary.Unregister(this);
        _gamepad.Stop();
        _steamGrips.Stop();
    }

    private void RecordHotkey_Click(object sender, RoutedEventArgs e)
    {
        var target = (RecordingSlot)((FrameworkElement)sender).Tag;
        if (_viewModel.Recording == target)
        {
            StopRecordingHotkey();
            return;
        }

        // Neither binding should toggle while the other one is being recorded.
        SuspendHotkeys();
        _viewModel.Recording = target;
        if (_viewModel.IsRecordingGrips)
            _steamGrips.Start(new WindowInteropHelper(this).Handle, GamepadButtons.None, GamepadButtons.None);
        else
            _gamepad.Start(GamepadButtons.None, GamepadButtons.None);

        Keyboard.ClearFocus();
        Focus();
    }

    private void ClearSecondary_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.ClearSecondaryHotkey();
        StopRecordingHotkey();
    }

    private void OnGamepadPress(GamepadButtons buttons)
    {
        if (!_viewModel.IsRecordingHotkey)
        {
            _idleBlackoutWatcher.OnGamepadHotkey();
            _blackoutController.Toggle((buttons & HotkeyDefinition.SteamGrips) != 0
                ? BlackoutTrigger.SteamGrip : BlackoutTrigger.Hotkey);
        }
        else if (_viewModel.TryRecord(HotkeyDefinition.FromGamepad(buttons)))
            StopRecordingHotkey();
    }

    private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_viewModel.IsRecordingHotkey)
            return;

        e.Handled = true;

        // Alt-qualified presses arrive as Key.System with the real key in SystemKey.
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (key == Key.Escape)
        {
            StopRecordingHotkey();
            return;
        }

        // Steam can also send keyboard events for a grip. Only the selected
        // recording source is allowed to commit the shortcut.
        if (!_viewModel.IsRecordingGrips && !e.IsRepeat && _viewModel.TryRecord(HotkeyDefinition.FromKey(key, Keyboard.Modifiers)))
            StopRecordingHotkey();
    }

    private void StopRecordingHotkey()
    {
        _viewModel.Recording = RecordingSlot.None;
        ApplyHotkeys();
    }

    protected override void OnDeactivated(EventArgs e)
    {
        // Recording holds the hotkey unregistered. Clicking away mid-recording
        // would otherwise leave the app with no working hotkey and no sign of why.
        if (_viewModel.IsRecordingHotkey)
            StopRecordingHotkey();

        base.OnDeactivated(e);
    }

    private void ViewModel_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.StartWithWindows):
                SyncStartWithWindows();
                break;

            case nameof(MainViewModel.IdleBlackoutEnabled):
                _idleBlackoutWatcher.Sync();
                break;
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case NativeInterop.WM_HOTKEY when wParam.ToInt32() is PrimaryId or SecondaryId:
                var slot = wParam.ToInt32() == PrimaryId ? _primary : _secondary;
                if (slot.HandleMessage(_rawInputSinkRegistered))
                    _blackoutController.Toggle(BlackoutTrigger.Hotkey);

                handled = true;
                break;

            case 0x00FE: // WM_INPUT_DEVICE_CHANGE, invalidate recycled HID handles.
                _steamGrips.Forget(lParam);
                break;

            case NativeInterop.WM_INPUT:
                HandleRawInput(lParam);
                // handled stays false so WPF runs DefWindowProc, which performs the
                // required WM_INPUT cleanup.
                break;

            case NativeInterop.WM_DISPLAYCHANGE:
            case NativeInterop.WM_DPICHANGED:
                // A monitor was plugged in, unplugged, rearranged or rescaled.
                _viewModel.RefreshDisplays();
                _blackoutController.HandleDisplayChange();
                break;
        }

        return IntPtr.Zero;
    }

    private void HandleRawInput(IntPtr lParam)
    {
        if (_steamGrips.TryProcess(lParam, out var grips))
        {
            if (grips != GamepadButtons.None)
                OnGamepadPress(grips);
            return;
        }

        if (RawInputInterop.TryGetKeyboardEvent(lParam, out RawKeyboardEvent keyboardEvent))
        {
            // Feed both matchers even if one claims the press. The other may
            // use the same key with different modifiers and needs every release.
            bool primary = _primary.ProcessKeyEvent(keyboardEvent.VirtualKey, keyboardEvent.IsKeyDown);
            bool secondary = _secondary.ProcessKeyEvent(keyboardEvent.VirtualKey, keyboardEvent.IsKeyDown);
            if (primary || secondary)
            {
                _blackoutController.Toggle(BlackoutTrigger.Hotkey);
                return;
            }

            _blackoutController.HandleKeyEvent(keyboardEvent.VirtualKey, keyboardEvent.IsKeyDown);
            return;
        }

        if (RawInputInterop.TryGetMouseEvent(lParam, out RawMouseEvent mouseEvent))
            _blackoutController.HandleMouseEvent(mouseEvent);
    }

    // ----------------------------------------------------------------- actions

    /// <summary>Turns on "Start with Windows", registering the startup this copy qualifies for.</summary>
    public void EnableStartWithWindows() => _viewModel.StartWithWindows = true;

    /// <summary>Blanks the screen on request from another instance (<c>--blackout</c>).</summary>
    public void ShowBlackoutFromCommandLine() => _blackoutController.Show(BlackoutTrigger.CommandLine);

    /// <summary>Blanks the screen, or takes it back, on request from another instance (<c>--toggle</c>).</summary>
    public void ToggleBlackoutFromCommandLine() => _blackoutController.Toggle(BlackoutTrigger.CommandLine);

    private void BlackoutNow_Click(object sender, RoutedEventArgs e)
    {
        _blackoutController.Toggle(BlackoutTrigger.Manual);
    }

    private void RefreshDisplays_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.RefreshDisplays();
    }

    private void OpenSettingsFolder_Click(object sender, RoutedEventArgs e)
    {
        string? folder = Path.GetDirectoryName(_viewModel.SettingsFilePath);
        if (string.IsNullOrWhiteSpace(folder))
            return;

        Directory.CreateDirectory(folder);
        OpenWithShell(folder);
    }

    private void OpenLog_Click(object sender, RoutedEventArgs e)
    {
        if (!File.Exists(AppDiagnostics.LogPath))
        {
            MessageBox.Show(this, "Nothing has been logged yet.", "OLED Saver", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        OpenWithShell(AppDiagnostics.LogPath);
    }

    private void OpenWithShell(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppDiagnostics.Warning($"Failed to open '{path}'.", ex);
        }
    }

    private void OnBlackoutActiveChanged(object? sender, bool isActive)
    {
        _viewModel.IsBlackoutActive = isActive;

        if (_trayIcon != null)
            _trayIcon.Text = isActive ? "OLED Saver — blacked out" : "OLED Saver";
    }

    /// <summary>
    /// Mirrors "Start with Windows" into whichever of the two startup mechanisms
    /// applies, and never both: an app started twice at logon has its second copy
    /// hand over to the first, which opens the settings window.
    /// </summary>
    private void SyncStartWithWindows()
    {
        string? exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath))
            return;

        try
        {
            // Starting elevated with no prompt is only safe for an exe that nothing
            // without administrator rights can swap out. From anywhere else it would
            // hand those rights to whoever replaced the file.
            if (Elevation.IsElevated && Elevation.IsProtectedFromNonAdministrators(exePath))
            {
                _startupTaskService.Sync(_viewModel.StartWithWindows, exePath);
                _startupRegistrySyncService.Sync(false, exePath);
                StartupHintText.Text = _viewModel.StartWithWindows ? StartupHintElevated : StartupHintOff;
                return;
            }

            if (Elevation.IsElevated)
            {
                // Elevated, but from a folder that is not protected: the task, if an
                // earlier copy registered one, is removed rather than left pointing at
                // an exe this copy has replaced as the one that starts at logon.
                _startupTaskService.Sync(false, exePath);
            }
            else if (_startupTaskService.Exists())
            {
                // Set up by an elevated copy; only an elevated one may change it.
                _startupRegistrySyncService.Sync(false, exePath);
                StartupHintText.Text = _viewModel.StartWithWindows ? StartupHintTaskOwnedElsewhere : StartupHintTaskPendingRemoval;
                return;
            }

            _startupRegistrySyncService.Sync(_viewModel.StartWithWindows, exePath);
            StartupHintText.Text = _viewModel.StartWithWindows ? StartupHintNotElevated : StartupHintOff;
        }
        catch (Exception ex)
        {
            AppDiagnostics.Warning("Failed to synchronize the Start with Windows setting.", ex);
        }
    }

    private const string StartupHintElevated =
        "Starts into the tray at logon as administrator, so the hotkey also works while an elevated program or game has focus.";

    private const string StartupHintNotElevated =
        "Starts into the tray at logon. While a program running as administrator has focus, the hotkey may not reach OLED Saver: "
        + "to start it as administrator instead, install it under Program Files and run it as administrator once.";

    private const string StartupHintTaskOwnedElsewhere =
        "Starts as administrator at logon. Run OLED Saver as administrator to change this.";

    private const string StartupHintTaskPendingRemoval =
        "Still starts as administrator at logon until OLED Saver runs as administrator, which removes the startup task.";

    private const string StartupHintOff =
        "Starts straight into the tray at logon, ready for the hotkey.";

    // -------------------------------------------------------------- tray / show

    private void InitializeTrayIcon()
    {
        _trayIcon = new System.Windows.Forms.NotifyIcon
        {
            Text = "OLED Saver",
            Visible = true
        };

        _trayIconImage = TryLoadTrayIcon();
        _trayIcon.Icon = _trayIconImage ?? System.Drawing.SystemIcons.Application;

        var contextMenu = new System.Windows.Forms.ContextMenuStrip();
        contextMenu.Items.Add("Black out now", null, (_, _) => _blackoutController.Show(BlackoutTrigger.Manual));
        contextMenu.Items.Add("Settings…", null, (_, _) => ShowAndActivate());
        contextMenu.Items.Add("Check for updates…", null, async (_, _) =>
        {
            // The dialogs need a visible owner, and the tray is exactly where the
            // window is not.
            ShowAndActivate();
            await UpdateCoordinator.CheckAsync(this, manual: true);
        });
        contextMenu.Items.Add("-");
        contextMenu.Items.Add("Quit", null, (_, _) => ExitApplication());
        _trayIcon.ContextMenuStrip = contextMenu;
        _trayIcon.DoubleClick += (_, _) => ShowAndActivate();
    }

    private static System.Drawing.Icon? TryLoadTrayIcon()
    {
        try
        {
            // The executable's own icon works in dev and in a single-file publish
            // without shipping a separate content file.
            string? exePath = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath))
                return System.Drawing.Icon.ExtractAssociatedIcon(exePath);
        }
        catch
        {
            // The caller falls back to the system icon.
        }

        return null;
    }

    public void StartHiddenInTray()
    {
        ShowInTaskbar = false;

        // Forces the handle (and with it OnSourceInitialized, the hotkey and the
        // input sink) to exist even though no window is ever shown.
        new WindowInteropHelper(this).EnsureHandle();
        HideToTray();
    }

    public void ShowAndActivate()
    {
        ShowInTaskbar = true;
        Show();
        WindowState = WindowState.Normal;
        Activate();

        // Toggling Topmost once is what reliably brings a window back to the
        // foreground from the tray.
        Topmost = true;
        Topmost = false;
        Focus();
    }

    private void HideToTray()
    {
        ShowInTaskbar = false;
        Hide();
    }

    // Minimize really minimizes: it carries the standard minimize glyph, and two
    // title-bar buttons that look different and do the same thing are a puzzle.
    // Hiding to the tray is what the close button is for, and its tooltip says so.
    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void CloseButton_Click(object sender, RoutedEventArgs e) => HideToTray();

    private void Quit_Click(object sender, RoutedEventArgs e) => ExitApplication();

    private async void CheckForUpdates_Click(object sender, RoutedEventArgs e) =>
        await UpdateCoordinator.CheckAsync(this, manual: true);

    /// <summary>
    /// Ends the app the ordinary way while the updater waits for this process to exit.
    /// It has to be the ordinary way: the tray icon has to go and the debounced settings
    /// save has to be flushed, and an update that costs the user those is not an
    /// improvement.
    /// </summary>
    internal void ExitForUpdate() => ExitApplication();

    /// <summary>
    /// Releases everything the process holds, without shutting the application
    /// down. Called on the session-ending path, where the process disappears
    /// without <see cref="OnClosed"/> ever running.
    /// </summary>
    public void PrepareForShutdown() => Teardown();

    private void ExitApplication()
    {
        _isExiting = true;

        // Torn down before Shutdown rather than relying on OnClosed: a tray icon
        // that outlives its process leaves a ghost in the notification area until
        // the user hovers over it.
        Teardown();

        System.Windows.Application.Current.Shutdown();
    }

    /// <summary>
    /// Releases the hotkey, the input sinks, the tray icon and the blackout, and
    /// flushes any pending save. Idempotent, because it runs on the way out
    /// through either the tray or the window.
    /// </summary>
    private void Teardown()
    {
        if (_isTornDown)
            return;

        _isTornDown = true;

        _viewModel.PropertyChanged -= ViewModel_PropertyChanged;
        _blackoutController.ActiveChanged -= OnBlackoutActiveChanged;

        _idleBlackoutWatcher.Dispose();
        _blackoutController.Dispose();

        SuspendHotkeys();
        RawInputInterop.UnregisterKeyboardSink();
        _hwndSource?.RemoveHook(WndProc);

        DisposeTrayIcon();

        // Flushes any debounced save before the process goes away.
        _viewModel.Dispose();

        // The log is written on a background thread, so the last entries are
        // still in memory at this point — including whatever explains why the app
        // is shutting down.
        AppDiagnostics.Flush();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        // Closing the window means "get out of my way", not "stop working": the
        // hotkey has to keep working from the tray.
        if (!_isExiting)
        {
            e.Cancel = true;
            HideToTray();
        }

        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        Teardown();
        base.OnClosed(e);
    }

    private void DisposeTrayIcon()
    {
        if (_trayIcon != null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }

        _trayIconImage?.Dispose();
        _trayIconImage = null;
    }
}
