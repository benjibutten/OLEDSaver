namespace OLEDSaver.Input;

/// <summary>
/// A grip can reach us through both its native report and Steam's keyboard,
/// mouse or controller mapping. Suppress only echoes across these paths.
/// </summary>
internal sealed class SteamGripEchoFilter
{
    private long? _lastPress;
    private bool _lastWasGrip;

    public bool TryClaim(bool grip, long nowMs)
    {
        if (_lastWasGrip != grip && _lastPress is long last && nowMs - last < 120)
            return false;

        _lastPress = nowMs;
        _lastWasGrip = grip;
        return true;
    }
}
