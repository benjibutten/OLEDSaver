using System.Windows;
using OLEDSaver.Helpers;
using OLEDSaver.Input;

namespace OLEDSaver.Services;

public interface IHotkeyRegistrationService
{
    bool Register(object host, int id, HotkeyDefinition hotkey);

    void Unregister(object host, int id);
}

/// <summary>
/// One keyboard slot. Both delivery paths must share its registration state
/// and press history, independently of any other slot.
/// </summary>
public sealed class HotkeyRegistrationController
{
    private readonly int _id;
    private readonly IHotkeyRegistrationService _service;
    private readonly RawInputHotkeyMatcher _matcher = new();

    public HotkeyRegistrationController(int id, IHotkeyRegistrationService? service = null)
    {
        _id = id;
        _service = service ?? new NativeHotkeyRegistrationService();
    }

    public bool IsRegistered { get; private set; }

    public void Configure(object host, HotkeyDefinition hotkey, IEnumerable<uint> heldModifiers, bool keyHeld)
    {
        Unregister(host);
        if (hotkey.VirtualKey == 0)
            return;

        IsRegistered = _service.Register(host, _id, hotkey);
        _matcher.Configure(hotkey, heldModifiers, keyHeld);
    }

    public void Unregister(object host)
    {
        if (IsRegistered)
            _service.Unregister(host, _id);
        IsRegistered = false;
    }

    // Never use raw input to bypass another application's ownership of a key.
    public bool ProcessKeyEvent(uint key, bool isDown) =>
        IsRegistered && _matcher.ProcessKeyEvent(key, isDown);

    public bool HandleMessage(bool hasRawInput) =>
        IsRegistered && (!hasRawInput || _matcher.TryHandleHotkeyMessage());

    private sealed class NativeHotkeyRegistrationService : IHotkeyRegistrationService
    {
        public bool Register(object host, int id, HotkeyDefinition hotkey)
        {
            return hotkey.IsSet
                && host is Window window
                && NativeInterop.RegisterGlobalHotkey(window, id, (uint)hotkey.Modifiers, hotkey.VirtualKey);
        }

        public void Unregister(object host, int id)
        {
            if (host is Window window)
                NativeInterop.UnregisterGlobalHotkey(window, id);
        }
    }
}
