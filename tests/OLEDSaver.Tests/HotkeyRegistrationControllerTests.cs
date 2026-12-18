using OLEDSaver.Input;
using OLEDSaver.Services;
using Xunit;

namespace OLEDSaver.Tests;

public class HotkeyRegistrationControllerTests
{
    private sealed class Registry : IHotkeyRegistrationService
    {
        public Dictionary<int, HotkeyDefinition> Active { get; } = new();

        public bool Register(object host, int id, HotkeyDefinition hotkey) =>
            !Active.ContainsValue(hotkey) && Active.TryAdd(id, hotkey);

        public void Unregister(object host, int id) => Active.Remove(id);
    }

    [Fact]
    public void Same_key_with_different_modifiers_has_independent_press_history()
    {
        var registry = new Registry();
        var primary = new HotkeyRegistrationController(1, registry);
        var secondary = new HotkeyRegistrationController(2, registry);
        primary.Configure(this, HotkeyDefinition.Default, [0xA2, 0xA4], false);
        secondary.Configure(this, new HotkeyDefinition(HotkeyModifiers.Control, 'B'), [0xA2, 0xA4], false);

        Assert.True(primary.ProcessKeyEvent('B', true));
        Assert.False(secondary.ProcessKeyEvent('B', true));
        Assert.False(primary.HandleMessage(hasRawInput: true));
        foreach (var slot in new[] { primary, secondary })
        {
            slot.ProcessKeyEvent('B', false);
            slot.ProcessKeyEvent(0xA4, false);
        }

        Assert.False(primary.ProcessKeyEvent('B', true));
        Assert.True(secondary.ProcessKeyEvent('B', true));
        Assert.False(secondary.HandleMessage(hasRawInput: true));
    }

    [Fact]
    public void Failed_registration_cannot_bypass_ownership_or_disable_the_other_slot()
    {
        var registry = new Registry();
        var primary = new HotkeyRegistrationController(1, registry);
        var secondary = new HotkeyRegistrationController(2, registry);
        primary.Configure(this, HotkeyDefinition.Default, [], false);
        secondary.Configure(this, HotkeyDefinition.Default, [0xA2, 0xA4], false);
        Assert.False(secondary.IsRegistered);
        Assert.False(secondary.ProcessKeyEvent('B', true));
        Assert.False(secondary.HandleMessage(hasRawInput: false));
        Assert.True(primary.HandleMessage(hasRawInput: false));
        primary.Unregister(this);
        Assert.False(primary.HandleMessage(hasRawInput: true));
        Assert.Empty(registry.Active);
    }

    [Fact]
    public void Changing_to_gamepad_or_clearing_releases_only_the_second_registration()
    {
        var registry = new Registry();
        var primary = new HotkeyRegistrationController(1, registry);
        var secondary = new HotkeyRegistrationController(2, registry);
        primary.Configure(this, HotkeyDefinition.Default, [], false);
        foreach (var replacement in new[] { HotkeyDefinition.FromGamepad(GamepadButtons.X), HotkeyDefinition.None })
        {
            secondary.Configure(this, new HotkeyDefinition(HotkeyModifiers.Shift, 'S'), [], false);
            Assert.True(secondary.IsRegistered);
            secondary.Configure(this, replacement, [], false);
            Assert.False(secondary.IsRegistered);
            Assert.Equal(1, Assert.Single(registry.Active).Key);
        }
    }
}
