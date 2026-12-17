using System.Windows.Threading;
using OLEDSaver.Helpers;
using OLEDSaver.Input;

namespace OLEDSaver.Services;

/// <summary>
/// Listen passively to the controller's vendor HID collection. Steam retains
/// control of its profiles, desktop emulation, and all other buttons.
/// </summary>
internal sealed class SteamGripWatcher
{
    private const int TimeoutMs = 1500;
    private readonly Action<bool> _connectionChanged;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly byte[] _buffer = new byte[8192];
    private readonly Dictionary<nint, bool> _devices = new();
    private readonly Dictionary<nint, (GamepadButtons Buttons, long Seen)> _pads = new();
    private GamepadHotkeyMatcher? _matcher;

    public SteamGripWatcher(Action<bool> connectionChanged)
    {
        _connectionChanged = connectionChanged;
        _timer.Tick += (_, _) => ExpireInactivePads();
    }

    public void Start(nint hwnd, GamepadButtons first, GamepadButtons second)
    {
        Stop();
        if (RawInputInterop.RegisterSteamSink(hwnd))
        {
            _matcher = new GamepadHotkeyMatcher(first, second);
            _timer.Start();
        }
        _connectionChanged(false);
    }

    public void Stop()
    {
        if (_matcher == null)
            return;

        _timer.Stop();
        RawInputInterop.UnregisterSteamSink();
        _matcher = null;
        _devices.Clear();
        _pads.Clear();
    }

    public void Forget(nint device)
    {
        _devices.Remove(device);
        if (!_pads.Remove(device, out var previous))
            return;

        _matcher?.Process(device, previous.Buttons, null);
        if (_pads.Count == 0)
            _connectionChanged(false);
    }

    // The Puck stays plugged in when the controller itself goes to sleep.
    private void ExpireInactivePads()
    {
        long now = Environment.TickCount64;
        foreach (var pad in _pads)
        {
            if (now - pad.Value.Seen >= TimeoutMs)
                Forget(pad.Key);
        }
    }

    public bool TryProcess(nint packet, out GamepadButtons match)
    {
        match = GamepadButtons.None;
        if (_matcher == null || !RawInputInterop.TryReadHid(packet, _buffer, out var device,
            out int stride, out var reports))
            return false;

        if (!_devices.TryGetValue(device, out bool allowed))
            _devices[device] = allowed = RawInputInterop.IsSteamController(device);
        if (!allowed)
            return true;

        long now = Environment.TickCount64;
        for (int offset = 0; offset < reports.Length; offset += stride)
        {
            if (!SteamGripReport.TryDecode(reports.Slice(offset, stride), out var buttons))
                continue;

            bool known = _pads.TryGetValue(device, out var last);
            if (known && now - last.Seen >= TimeoutMs)
            {
                Forget(device);
                known = false;
            }

            _pads[device] = (buttons, now);
            if (!known && _pads.Count == 1)
                _connectionChanged(true);
            if (known && buttons == last.Buttons)
                continue;

            var result = _matcher.Process(device, known ? last.Buttons : null, buttons);
            if (match == GamepadButtons.None)
                match = result;
        }
        return true;
    }
}
