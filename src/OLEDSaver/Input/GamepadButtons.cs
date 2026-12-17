namespace OLEDSaver.Input;

/// <summary>
/// The low word matches XINPUT_GAMEPAD.wButtons. Triggers occupy separate bits
/// above it because XInput reports them as two independent analog values.
/// </summary>
[Flags]
public enum GamepadButtons : uint
{
    None = 0,
    DPadUp = 0x0001,
    DPadDown = 0x0002,
    DPadLeft = 0x0004,
    DPadRight = 0x0008,
    Start = 0x0010,
    Back = 0x0020,
    L3 = 0x0040,
    R3 = 0x0080,
    LB = 0x0100,
    RB = 0x0200,
    A = 0x1000,
    B = 0x2000,
    X = 0x4000,
    Y = 0x8000,
    LT = 0x10000,
    RT = 0x20000,

    // The 2026 Steam Controller exposes these only in its own HID reports.
    L4 = 0x40000,
    R4 = 0x80000,
    L5 = 0x100000,
    R5 = 0x200000
}
