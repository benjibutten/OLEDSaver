using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using OLEDSaver.Helpers;
using OLEDSaver.Input;
using OLEDSaver.Models;
using OLEDSaver.Services;

namespace OLEDSaver.ViewModels;

public enum RecordingSlot { None, Primary, Secondary, PrimaryGrips, SecondaryGrips }

/// <summary>
/// The single view model behind the settings window. It also serves as the
/// options source the blackout and the idle watcher read, so there is exactly one
/// copy of every setting in the process.
///
/// Every setter writes through to <see cref="AppSettings"/> and asks for a
/// debounced save: the UI has sliders and checkboxes, and rewriting the file on
/// every tick of a drag would be a lot of disk churn for no benefit.
/// </summary>
public sealed class MainViewModel : ObservableObject, IBlackoutOptions, IIdleBlackoutOptions, IDisposable
{
    private static readonly TimeSpan SaveDebounce = TimeSpan.FromMilliseconds(600);

    private readonly SettingsStore _store;
    private readonly AppSettings _settings;
    private readonly DispatcherTimer _saveTimer;

    private bool _isBlackoutActive;
    private RecordingSlot _recording;
    private bool _primaryRegistered;
    private bool _secondaryRegistered;
    private bool? _gamepadConnected;
    private bool? _steamConnected;
    private bool _duplicate;
    private bool _disposed;

    public MainViewModel(SettingsStore? store = null)
    {
        _store = store ?? new SettingsStore();
        _settings = _store.Load();
        _store.EnsureSaved(_settings);

        _saveTimer = new DispatcherTimer { Interval = SaveDebounce };
        _saveTimer.Tick += OnSaveTimerTick;

        Displays = new ObservableCollection<DisplayOptionViewModel>();
        MigrateLegacyDisplaySelection();
        RefreshDisplays();
    }

    public ObservableCollection<DisplayOptionViewModel> Displays { get; }

    public string SettingsFilePath => _store.SettingsFilePath;

    // ---------------------------------------------------------------- hotkey

    public HotkeyDefinition Hotkey => _settings.GetHotkey();
    public HotkeyDefinition SecondaryHotkey => _settings.GetSecondaryHotkey();

    public RecordingSlot Recording
    {
        get => _recording;
        set
        {
            if (SetProperty(ref _recording, value))
            {
                _duplicate = false;
                OnPropertyChanged(nameof(HotkeyWarning));
                OnPropertyChanged(nameof(StatusText));
            }
        }
    }

    public bool IsRecordingHotkey => Recording != RecordingSlot.None;
    public bool IsRecordingGrips => Recording is RecordingSlot.PrimaryGrips or RecordingSlot.SecondaryGrips;

    public bool TryRecord(HotkeyDefinition value)
    {
        if (!IsRecordingHotkey || !value.IsSet || IsRecordingGrips != value.IsSteamGrip)
            return false;

        bool primary = Recording is RecordingSlot.Primary or RecordingSlot.PrimaryGrips;
        if (value.ConflictsWith(primary ? SecondaryHotkey : Hotkey))
        {
            _duplicate = true;
            OnPropertyChanged(nameof(HotkeyWarning));
            return false;
        }

        if (primary)
            _settings.SetHotkey(value);
        else
            _settings.SetSecondaryHotkey(value);

        OnPropertyChanged(primary ? nameof(Hotkey) : nameof(SecondaryHotkey));
        RequestSave();
        return true;
    }

    public void ClearSecondaryHotkey()
    {
        _settings.SetSecondaryHotkey(HotkeyDefinition.None);
        OnPropertyChanged(nameof(SecondaryHotkey));
        RequestSave();
    }

    public void SetRegistrationState(bool primary, bool secondary)
    {
        _primaryRegistered = primary;
        _secondaryRegistered = secondary;
        _gamepadConnected = null;
        _steamConnected = null;
        NotifyHotkeyState();
    }

    public void SetGamepadConnected(bool connected)
    {
        _gamepadConnected = connected;
        NotifyHotkeyState();
    }

    public void SetSteamConnected(bool connected)
    {
        _steamConnected = connected;
        NotifyHotkeyState();
    }

    private bool IsActive(HotkeyDefinition hotkey, bool registered) => hotkey.IsGamepad
        ? (hotkey.IsSteamGrip ? _steamConnected : _gamepadConnected) == true
        : registered;

    private void NotifyHotkeyState()
    {
        OnPropertyChanged(nameof(HotkeyWarning));
        OnPropertyChanged(nameof(StatusText));
    }

    public string ActiveHotkeyText
    {
        get
        {
            string primary = IsActive(Hotkey, _primaryRegistered) ? Hotkey.DisplayText : string.Empty;
            if (!IsActive(SecondaryHotkey, _secondaryRegistered))
                return primary;

            return primary.Length == 0 ? SecondaryHotkey.DisplayText : $"{primary} or {SecondaryHotkey.DisplayText}";
        }
    }

    public bool IsHotkeyKey(uint key) =>
        (_primaryRegistered && Hotkey.VirtualKey == key) || (_secondaryRegistered && SecondaryHotkey.VirtualKey == key);

    public string HotkeyWarning
    {
        get
        {
            if (_duplicate)
                return "That shortcut is already in use or overlaps the other combination. Try another or press Esc to cancel.";

            if (IsRecordingGrips && _steamConnected == false)
                return "Waiting for a Steam Controller (2026). Wake the controller and release all rear buttons.";

            if (IsRecordingHotkey)
                return string.Empty;

            var warnings = new List<string>();
            if (Hotkey.VirtualKey != 0 && !_primaryRegistered)
                warnings.Add("Windows could not register the primary shortcut. Try another combination.");
            if (SecondaryHotkey.VirtualKey != 0 && !_secondaryRegistered)
                warnings.Add("Windows could not register the secondary shortcut. Try another combination.");
            if (_gamepadConnected == false)
                warnings.Add("Waiting for an XInput controller.");
            if (_steamConnected == false)
                warnings.Add("Waiting for a Steam Controller (2026).");
            if (Hotkey.HasNoModifier || SecondaryHotkey.HasNoModifier)
                warnings.Add("A shortcut without modifiers takes that key away from other applications.");

            return string.Join("\n", warnings);
        }
    }

    // -------------------------------------------------------------- displays

    public DisplayTargetMode DisplayTargetMode
    {
        get => _settings.DisplayTargetMode;
        set
        {
            if (_settings.DisplayTargetMode == value)
                return;

            _settings.DisplayTargetMode = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsAllDisplaysMode));
            OnPropertyChanged(nameof(IsPrimaryOnlyMode));
            OnPropertyChanged(nameof(IsSelectedDisplaysMode));
            RequestSave();
        }
    }

    // Three bools rather than a converter: RadioButton.IsChecked binds to them
    // directly, and the "unset" half of a radio change needs no handling.
    public bool IsAllDisplaysMode
    {
        get => DisplayTargetMode == DisplayTargetMode.AllDisplays;
        set
        {
            if (value)
                DisplayTargetMode = DisplayTargetMode.AllDisplays;
        }
    }

    public bool IsPrimaryOnlyMode
    {
        get => DisplayTargetMode == DisplayTargetMode.PrimaryOnly;
        set
        {
            if (value)
                DisplayTargetMode = DisplayTargetMode.PrimaryOnly;
        }
    }

    public bool IsSelectedDisplaysMode
    {
        get => DisplayTargetMode == DisplayTargetMode.SelectedDisplays;
        set
        {
            if (value)
                DisplayTargetMode = DisplayTargetMode.SelectedDisplays;
        }
    }

    public IReadOnlyCollection<string> SelectedDisplayIds => _settings.SelectedDisplayIds;

    /// <summary>
    /// Rebuilds the monitor list from Windows. Called at startup and whenever the
    /// display layout changes, so unplugging the OLED does not leave a stale row
    /// in the settings window.
    ///
    /// Ticks in <see cref="AppSettings.SelectedDisplayIds"/> are kept for monitors
    /// that are not currently attached: a display that is merely switched off
    /// should still be selected when it comes back.
    /// </summary>
    public void RefreshDisplays()
    {
        Displays.Clear();

        foreach (DisplayInfo display in DisplayService.GetDisplays())
        {
            bool isSelected = _settings.SelectedDisplayIds.Contains(display.StableId, StringComparer.OrdinalIgnoreCase);
            Displays.Add(new DisplayOptionViewModel(display, isSelected, OnDisplaySelectionChanged));
        }

        OnPropertyChanged(nameof(Displays));
    }

    /// <summary>
    /// Moves a pre-schema-2 selection off GDI slot names and onto the monitors
    /// themselves; see <see cref="DisplayService.MigrateLegacySelection"/> for why
    /// the slot names had to go. Runs once, at startup, because it can only read
    /// the slots as they stand at this moment.
    /// </summary>
    private void MigrateLegacyDisplaySelection()
    {
        if (_settings.LoadedSchemaVersion >= AppSettings.StableDisplayIdSchemaVersion)
            return;

        if (_settings.SelectedDisplayIds.Count == 0)
            return;

        List<string> before = _settings.SelectedDisplayIds;

        _settings.SelectedDisplayIds = DisplayService
            .MigrateLegacySelection(DisplayService.GetDisplays(), before)
            .ToList();

        // Dropping the last id leaves the mode describing something the app will
        // not do — "only the displays I tick" with nothing ticked blanks all of
        // them — and Normalize is where that correction already lives.
        _settings.Normalize();

        AppDiagnostics.Info(
            $"Migrated {before.Count} saved display selection(s) to monitor device paths; "
            + $"{_settings.SelectedDisplayIds.Count} resolved to an attached monitor.");

        _store.Save(_settings);
    }

    private void OnDisplaySelectionChanged(DisplayOptionViewModel option)
    {
        if (option.IsSelected)
        {
            if (!_settings.SelectedDisplayIds.Contains(option.Id, StringComparer.OrdinalIgnoreCase))
                _settings.SelectedDisplayIds.Add(option.Id);
        }
        else
        {
            _settings.SelectedDisplayIds.RemoveAll(id => string.Equals(id, option.Id, StringComparison.OrdinalIgnoreCase));
        }

        // Ticking a monitor is what the user means by "these displays", so the
        // mode follows along instead of making them click the radio button too.
        //
        // Unticking the last one has to move the radio button back, because an
        // empty selection resolves to every display: leaving the UI on "only the
        // ones I tick below" while the next blackout covers the LCD as well is the
        // one state where the window would be lying about what it will do.
        DisplayTargetMode = _settings.SelectedDisplayIds.Count > 0
            ? DisplayTargetMode.SelectedDisplays
            : DisplayTargetMode.AllDisplays;

        RequestSave();
    }

    // -------------------------------------------------------------- dismissal

    public bool DismissOnKeyPress
    {
        get => _settings.DismissOnKeyPress;
        set => SetSetting(_settings.DismissOnKeyPress, value, v => _settings.DismissOnKeyPress = v, nameof(DismissTriggers));
    }

    public bool DismissOnMouseMove
    {
        get => _settings.DismissOnMouseMove;
        set => SetSetting(_settings.DismissOnMouseMove, value, v => _settings.DismissOnMouseMove = v, nameof(DismissTriggers));
    }

    public bool DismissOnMouseClick
    {
        get => _settings.DismissOnMouseClick;
        set => SetSetting(_settings.DismissOnMouseClick, value, v => _settings.DismissOnMouseClick = v, nameof(DismissTriggers));
    }

    public int MouseMoveThresholdPixels
    {
        get => _settings.MouseMoveThresholdPixels;
        set => SetSetting(
            _settings.MouseMoveThresholdPixels,
            Math.Clamp(value, AppSettings.MinMouseMoveThresholdPixels, AppSettings.MaxMouseMoveThresholdPixels),
            v => _settings.MouseMoveThresholdPixels = v);
    }

    public DismissTriggers DismissTriggers => _settings.GetDismissTriggers();

    public bool ShowHintOnBlackout
    {
        get => _settings.ShowHintOnBlackout;
        set => SetSetting(_settings.ShowHintOnBlackout, value, v => _settings.ShowHintOnBlackout = v);
    }

    public bool KeepDisplaysAwake
    {
        get => _settings.KeepDisplaysAwake;
        set => SetSetting(_settings.KeepDisplaysAwake, value, v => _settings.KeepDisplaysAwake = v);
    }

    // ------------------------------------------------------------ idle / startup

    public bool IdleBlackoutEnabled
    {
        get => _settings.IdleBlackoutEnabled;
        set => SetSetting(_settings.IdleBlackoutEnabled, value, v => _settings.IdleBlackoutEnabled = v);
    }

    public int IdleBlackoutMinutes
    {
        get => _settings.IdleBlackoutMinutes;
        set => SetSetting(
            _settings.IdleBlackoutMinutes,
            Math.Clamp(value, AppSettings.MinIdleBlackoutMinutes, AppSettings.MaxIdleBlackoutMinutes),
            v => _settings.IdleBlackoutMinutes = v);
    }

    public bool SkipIdleBlackoutWhenFullscreen
    {
        get => _settings.SkipIdleBlackoutWhenFullscreen;
        set => SetSetting(_settings.SkipIdleBlackoutWhenFullscreen, value, v => _settings.SkipIdleBlackoutWhenFullscreen = v);
    }

    public bool StartWithWindows
    {
        get => _settings.StartWithWindows;
        set => SetSetting(_settings.StartWithWindows, value, v => _settings.StartWithWindows = v);
    }

    // ---------------------------------------------------------------- status

    /// <summary>Mirrors the controller, so the window can show state and swap its button label.</summary>
    public bool IsBlackoutActive
    {
        get => _isBlackoutActive;
        set
        {
            if (SetProperty(ref _isBlackoutActive, value))
            {
                OnPropertyChanged(nameof(BlackoutButtonText));
                OnPropertyChanged(nameof(StatusText));
            }
        }
    }

    public string BlackoutButtonText => IsBlackoutActive ? "Turn the screen back on" : "Black out now";

    public string StatusText => Recording switch
    {
        RecordingSlot.Primary => "Recording primary shortcut — press keys or gamepad buttons",
        RecordingSlot.Secondary => "Recording secondary shortcut — press keys or gamepad buttons",
        RecordingSlot.PrimaryGrips or RecordingSlot.SecondaryGrips => "Hold the Steam rear buttons together, then release them",
        _ when IsBlackoutActive => "Blacked out",
        _ when ActiveHotkeyText is { Length: > 0 } keys => $"Ready — press {keys}",
        _ => "Ready"
    };

    // ------------------------------------------------------------ persistence

    private void SetSetting<T>(
        T current,
        T value,
        Action<T> apply,
        string? alsoNotify = null,
        [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(current, value))
            return;

        apply(value);
        OnPropertyChanged(propertyName);

        if (alsoNotify != null)
            OnPropertyChanged(alsoNotify);

        RequestSave();
    }

    private void RequestSave()
    {
        OnPropertyChanged(nameof(StatusText));

        if (_disposed)
            return;

        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void OnSaveTimerTick(object? sender, EventArgs e)
    {
        _saveTimer.Stop();
        _store.Save(_settings);
    }

    /// <summary>Flushes a pending debounced save. Called on exit.</summary>
    public void SaveNow()
    {
        _saveTimer.Stop();
        _store.Save(_settings);
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _saveTimer.Tick -= OnSaveTimerTick;
        SaveNow();
    }
}
