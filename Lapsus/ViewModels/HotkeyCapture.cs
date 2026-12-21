using Lapsus.Core.Input;
using Lapsus.Localization;
using System;
using System.Threading.Tasks;

namespace Lapsus.ViewModels;

public sealed class HotkeyCapture(IInputBackend backend, Func<bool> isEnabled, Action<string> reportFailure)
{
    private Action? _stopOwner;

    private bool _startedForRecording;

    // the reason when capture could not start, otherwise null
    public async Task<string?> BeginAsync(Action<HotkeyCaptureEvent> sink, Action stopOwner)
    {
        _stopOwner?.Invoke();

        if (!backend.IsRunning)
        {
            try
            {
                if (OperatingSystem.IsMacOS())
                    await Task.Run(() => backend.Start()).ConfigureAwait(true);
                else
                    backend.Start();
            }
            catch (Exception ex)
            {
                var failure = Localizer.Instance.Format("Status_StartFailed", ex.Message);
                _stopOwner = stopOwner;
                reportFailure(failure);
                return failure;
            }

            _startedForRecording = true;
        }

        _stopOwner = stopOwner;
        backend.BeginHotkeyCapture(sink);
        return null;
    }

    public void End()
    {
        _stopOwner = null;
        backend.CancelHotkeyCapture();

        if (!_startedForRecording)
            return;

        _startedForRecording = false;
        if (!isEnabled())
            backend.Stop();
    }

    public void CancelActive()
    {
        _stopOwner?.Invoke();
    }
}
