using System.Runtime.InteropServices;
using OLEDSaver.Input;

namespace OLEDSaver.Helpers;

internal static class XInputInterop
{
    public const int ControllerCount = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct State
    {
        public uint PacketNumber;
        public ushort Buttons;
        public byte LeftTrigger, RightTrigger;
        public short LeftX, LeftY, RightX, RightY;
    }

    [DllImport("xinput1_4.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint XInputGetState(uint index, out State state);

    /// <summary>A disconnected pad is distinct from a connected pad at rest.</summary>
    public static GamepadButtons? Read(int index, GamepadButtons previous)
    {
        if (XInputGetState((uint)index, out State state) != 0)
            return null;

        return Decode(state.Buttons, state.LeftTrigger, state.RightTrigger, previous);
    }

    internal static GamepadButtons Decode(ushort digital, byte left, byte right, GamepadButtons previous)
    {
        // Ignore reserved bits and stick movement. Separate press and release
        // thresholds keep a trigger resting near the halfway point from repeating.
        var buttons = (GamepadButtons)digital & HotkeyDefinition.DigitalButtons;
        if (left >= (previous.HasFlag(GamepadButtons.LT) ? 96 : 128))
            buttons |= GamepadButtons.LT;
        if (right >= (previous.HasFlag(GamepadButtons.RT) ? 96 : 128))
            buttons |= GamepadButtons.RT;
        return buttons;
    }
}
