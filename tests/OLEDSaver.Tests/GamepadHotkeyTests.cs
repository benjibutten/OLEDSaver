using OLEDSaver.Helpers;
using OLEDSaver.Input;
using Xunit;
using static OLEDSaver.Input.GamepadButtons;

namespace OLEDSaver.Tests;

public class GamepadHotkeyTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Direct_grips_and_steam_mappings_cannot_immediately_undo_one_another(bool gripFirst)
    {
        var filter = new SteamGripEchoFilter();
        Assert.True(filter.TryClaim(gripFirst, 30));
        Assert.False(filter.TryClaim(!gripFirst, 45));
        Assert.True(filter.TryClaim(gripFirst, 75));
        Assert.True(filter.TryClaim(!gripFirst, 325));
    }

    [Theory]
    [InlineData(0x42, 0x80, 0, 0x02, L4 | R4)]
    [InlineData(0x45, 0, 1, 0x04, L5 | R5)]
    [InlineData(0x47, 0x80, 1, 0x06, L4 | R4 | L5 | R5)]
    [InlineData(0x42, 0, 0, 0, None)]
    public void Steam_reports_only_rear_clicks_and_ignores_grip_touch(
        byte id, byte low, byte middle, byte high, GamepadButtons expected)
    {
        Assert.True(SteamGripReport.TryDecode([id, 0x59, low, middle, high, 0x30], out var buttons));
        Assert.Equal(expected, buttons);
    }

    [Fact]
    public void Unrelated_and_truncated_reports_do_not_count_as_releases()
    {
        Assert.False(SteamGripReport.TryDecode([0x42, 0, 0x80], out _));
        Assert.False(SteamGripReport.TryDecode([0x43, 0, 0, 0, 0, 0], out _));
        Assert.False(SteamGripReport.TryDecode([0x7B, 0, 0, 0, 0, 0], out _));
    }

    [Fact]
    public void Either_gamepad_shortcut_toggles_independently_on_its_own_press()
    {
        var matcher = new GamepadHotkeyMatcher(L4 | R4, L5 | R5);
        matcher.Process(0, null, None);
        Assert.Equal(None, matcher.Process(0, None, L4));
        Assert.Equal(L4 | R4, matcher.Process(0, L4, L4 | R4));
        Assert.Equal(None, matcher.Process(0, L4 | R4, None));
        Assert.Equal(L5 | R5, matcher.Process(0, None, L5 | R5));
        Assert.Equal(None, matcher.Process(0, L5 | R5, L5 | R5));
    }

    [Fact]
    public void Ambiguous_and_mixed_device_chords_are_rejected()
    {
        Assert.False(HotkeyDefinition.FromGamepad(A | L4).IsSet);
        var pair = HotkeyDefinition.FromGamepad(L4 | R4);
        var single = HotkeyDefinition.FromGamepad(L4);
        Assert.True(pair.ConflictsWith(single));
        Assert.True(single.ConflictsWith(pair));
        Assert.False(pair.ConflictsWith(HotkeyDefinition.FromGamepad(L4 | L5)));
        Assert.False(pair.ConflictsWith(HotkeyDefinition.None));
    }

    [Fact]
    public void XInput_maps_digital_buttons_and_filters_reserved_bits()
    {
        Assert.Equal(A | X | LB | DPadDown | R3 | Back, XInputInterop.Decode(0x5DA2, 0, 0, None));
        Assert.Equal(None, XInputInterop.Decode(0x0C00, 0, 0, None));
    }

    [Fact]
    public void Trigger_jitter_does_not_repeat_a_press()
    {
        Assert.Equal(None, XInputInterop.Decode(0, 127, 120, None));
        Assert.Equal(LT | RT, XInputInterop.Decode(0, 128, 255, None));
        Assert.Equal(LT, XInputInterop.Decode(0, 110, 95, LT | RT));
        Assert.Equal(None, XInputInterop.Decode(0, 0, 0, LT));
    }

    [Fact]
    public void Recording_waits_for_release_and_never_combines_two_controllers()
    {
        var recorder = new GamepadHotkeyMatcher(None);
        Assert.Equal(None, recorder.Process(0, null, None));
        Assert.Equal(None, recorder.Process(1, null, None));
        Assert.Equal(None, recorder.Process(1, None, Back));
        Assert.Equal(None, recorder.Process(0, None, A));
        Assert.Equal(None, recorder.Process(1, Back, Back | Start));
        Assert.Equal(None, recorder.Process(0, A, None));
        Assert.Equal(None, recorder.Process(1, Back | Start, Start));
        Assert.Equal(Back | Start, recorder.Process(1, Start, None));
    }

    [Fact]
    public void Disconnect_during_recording_discards_the_incomplete_chord()
    {
        var recorder = new GamepadHotkeyMatcher(None);
        recorder.Process(0, null, None);
        recorder.Process(0, None, X);
        Assert.Equal(None, recorder.Process(0, X, null));
        recorder.Process(3, null, None);
        recorder.Process(3, None, Y);
        Assert.Equal(Y, recorder.Process(3, Y, None));
    }

    [Fact]
    public void A_gamepad_must_return_to_neutral_on_start_and_reconnect()
    {
        var matcher = new GamepadHotkeyMatcher(A);
        Assert.Equal(None, matcher.Process(2, null, A));
        Assert.Equal(None, matcher.Process(2, A, None));
        Assert.Equal(A, matcher.Process(2, None, A));
        Assert.Equal(None, matcher.Process(2, A, null));
        Assert.Equal(None, matcher.Process(2, null, A));
        Assert.Equal(None, matcher.Process(2, A, None));
        Assert.Equal(A, matcher.Process(2, None, A));
    }

    [Fact]
    public void Only_a_fresh_press_completing_the_exact_chord_toggles()
    {
        var matcher = new GamepadHotkeyMatcher(LB | RB);
        matcher.Process(0, null, None);
        Assert.Equal(None, matcher.Process(0, None, LB));
        Assert.Equal(LB | RB, matcher.Process(0, LB, LB | RB));
        Assert.Equal(None, matcher.Process(0, LB | RB, LB | RB));
        Assert.Equal(None, matcher.Process(0, LB | RB, LB | RB | A));
        Assert.Equal(None, matcher.Process(0, LB | RB | A, LB | RB));
        Assert.Equal(None, matcher.Process(0, LB | RB, RB));
        Assert.Equal(LB | RB, matcher.Process(0, RB, LB | RB));
    }
}
