using System.Windows.Threading;
using OLEDSaver.Helpers;
using OLEDSaver.Input;

namespace OLEDSaver.Services;

/// <summary>Poll only while recording a shortcut or using an XInput binding.</summary>
internal sealed class GamepadWatcher(Dispatcher dispatcher, Action<GamepadButtons> onPress, Action<bool> onConnection)
{
    private CancellationTokenSource? _session;

    public void Start(GamepadButtons binding, GamepadButtons alternate)
    {
        Stop();
        _session = new CancellationTokenSource();
        CancellationToken token = _session.Token;
        // Probing an empty XInput slot can block. Keep it off the window thread.
        _ = Task.Run(() => PollAsync(binding, alternate, token));
    }

    public void Stop()
    {
        _session?.Cancel();
        _session?.Dispose();
        _session = null;
    }

    private async Task PollAsync(GamepadButtons binding, GamepadButtons alternate, CancellationToken token)
    {
        var matcher = new GamepadHotkeyMatcher(binding, alternate);
        bool recording = (binding | alternate) == GamepadButtons.None;
        var previous = new GamepadButtons?[XInputInterop.ControllerCount];
        long nextProbe = 0;
        bool? connected = null;

        try
        {
            while (!token.IsCancellationRequested)
            {
                long now = Environment.TickCount64;
                bool probe = now >= nextProbe;
                if (probe)
                    nextProbe = now + (recording ? 500 : 2000);

                GamepadButtons pressed = GamepadButtons.None;
                for (int pad = 0; pad < previous.Length; pad++)
                {
                    if (!probe && previous[pad] == null)
                        continue;

                    GamepadButtons? current = XInputInterop.Read(pad, previous[pad].GetValueOrDefault());
                    if (current == previous[pad])
                        continue;

                    GamepadButtons match = matcher.Process(pad, previous[pad], current);
                    previous[pad] = current;
                    if (pressed == GamepadButtons.None)
                        pressed = match;
                }

                bool any = Array.Exists(previous, state => state.HasValue);
                if (any != connected || pressed != GamepadButtons.None)
                {
                    await dispatcher.InvokeAsync(() =>
                    {
                        // A queued report from a cancelled recording must never
                        // fire the newly restored hotkey.
                        if (token.IsCancellationRequested)
                            return;
                        if (connected != any)
                            onConnection(any);
                        if (pressed != GamepadButtons.None)
                            onPress(pressed);
                    });
                    connected = any;
                }

                await Task.Delay(any ? 20 : (int)Math.Max(1, nextProbe - now), token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested || dispatcher.HasShutdownStarted)
        {
            // Stopped or reconfigured.
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            AppDiagnostics.Warning("XInput is unavailable.", ex);
            await dispatcher.InvokeAsync(() =>
            {
                if (!token.IsCancellationRequested)
                    onConnection(false);
            });
        }
    }
}
