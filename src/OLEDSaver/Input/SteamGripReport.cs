using System.Buffers.Binary;

namespace OLEDSaver.Input;

/// <summary>Steam Controller (2026) input reports, independent of Steam Input mappings.</summary>
internal static class SteamGripReport
{
    // See SDL's Steam Triton driver and controller_structs.h. USB, Puck and
    // Bluetooth share the report ID, sequence byte and little-endian button
    // word. Grip *touch* bits are separate from physical clicks.
    public static bool TryDecode(ReadOnlySpan<byte> report, out GamepadButtons grips)
    {
        grips = GamepadButtons.None;
        if (report.Length < 6 || report[0] is not (0x42 or 0x45 or 0x47))
            return false;

        uint buttons = BinaryPrimitives.ReadUInt32LittleEndian(report[2..]);
        if ((buttons & 0x00020000) != 0) grips |= GamepadButtons.L4;
        if ((buttons & 0x00000080) != 0) grips |= GamepadButtons.R4;
        if ((buttons & 0x00040000) != 0) grips |= GamepadButtons.L5;
        if ((buttons & 0x00000100) != 0) grips |= GamepadButtons.R5;
        return true;
    }
}
