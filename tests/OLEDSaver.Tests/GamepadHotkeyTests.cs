using OLEDSaver.Helpers;
using OLEDSaver.Input;
using Xunit;
using static OLEDSaver.Input.GamepadButtons;

namespace OLEDSaver.Tests;

public class GamepadHotkeyTests
{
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
