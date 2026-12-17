namespace OLEDSaver.Input;

/// <summary>
/// Tracks each pad independently. Two empty slots put the matcher in record
/// mode, where it captures the first chord and commits it on full release.
/// </summary>
internal sealed class GamepadHotkeyMatcher(GamepadButtons binding, GamepadButtons alternate = GamepadButtons.None)
{
    private nint? _recordingPad;
    private GamepadButtons _chord;
    private readonly HashSet<nint> _armed = new();

    public GamepadButtons Process(nint pad, GamepadButtons? previous, GamepadButtons? current)
    {
        if (current == null)
        {
            _armed.Remove(pad);
            if (_recordingPad == pad)
                _recordingPad = null;
            return GamepadButtons.None;
        }

        // Starting up, finishing a recording and reconnecting all require a
        // neutral sample first. A button already down is never a new press.
        if (current == GamepadButtons.None)
            _armed.Add(pad);

        if (!_armed.Contains(pad))
            return GamepadButtons.None;

        if (binding != GamepadButtons.None || alternate != GamepadButtons.None)
        {
            // Releasing an extra button into the chord must not toggle either.
            return (current == binding || current == alternate) && (previous & current) != current
                ? current.Value : GamepadButtons.None;
        }

        if (_recordingPad == null && current != GamepadButtons.None)
        {
            _recordingPad = pad;
            _chord = current.Value;
        }

        if (_recordingPad != pad)
            return GamepadButtons.None;

        if (current == GamepadButtons.None)
        {
            _recordingPad = null;
            return _chord;
        }

        if ((current & _chord) == _chord)
            _chord = current.Value;

        return GamepadButtons.None;
    }
}
