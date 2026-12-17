using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using AssistArm.Control;
using AssistArm.Signal;

namespace AssistArm.App;

// Calibration and control runs.
public sealed partial class AppModel
{
    // MARK: Calibration

    public async Task StartCalibrationAsync()
    {
        if (_calibrator is not { } calibrator || !CanCalibrate || _isCalibrating) return;
        _isSwitching = true;
        RaiseState();
        try
        {
            await calibrator.StartAsync();
            _isCalibrating = true;
            _calibrationElapsed = 0;
            _liveRange = null;
            Info("Calibrating: relax, then contract each muscle fully");
            _calibrationTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Normal, (_, _) =>
            {
                if (_calibrator is not { } c) return;
                var progress = c.Progress;
                _calibrationElapsed = progress.Elapsed;
                _liveRange = progress.Range;
                Raise(nameof(CalibrateText));
                Raise(nameof(RangeText));
                Raise(nameof(HasRange));
            }, _dispatcher);
        }
        catch (Exception e) { Fail(e); }
        _isSwitching = false;
        RaiseState();
    }

    public async Task<ActivationRange?> StopCalibrationAsync()
    {
        if (_calibrator is not { } calibrator || !_isCalibrating) return null;
        _calibrationTimer?.Stop();
        _calibrationTimer = null;
        _isCalibrating = false;
        _isSwitching = true;
        RaiseState();
        var result = await calibrator.StopAsync();
        _liveRange = null;
        _isSwitching = false;
        Range = result;
        Info("Calibrated: " + string.Join(", ", Enumerable.Range(0, result.ChannelCount).Select(ch => $"ch{ch + 1} {result.Minimum[ch]:G3}…{result.Maximum[ch]:G3}")));
        return result;
    }

    public void ClearCalibration()
    {
        if (_isControlling) return;
        Range = null;
    }

    // MARK: Control

    public async Task StartControlAsync()
    {
        if (_pipeline is not { } pipeline || _servo is not { } servo || Range is not { } range || !CanControl || _isControlling) return;
        _isSwitching = true;
        RaiseState();
        try
        {
            if (_controller is null)
            {
                var created = new AssistController(pipeline, servo, _estimator, range, Configuration);
                created.Sample += Receive;
                created.Error += error => _dispatcher.BeginInvoke(async () =>
                {
                    Fail(error);
                    await StopControlAsync();
                });
                _controller = created;
            }
            var controller = _controller;
            controller.Update(range);
            controller.Update(Configuration);
            Buffers?.ClearControl();
            if (RecordTelemetry)
            {
                string path = Path.Combine(RecordingsDirectory, $"assist-{DateTime.Now:yyyyMMdd-HHmmss}.csv");
                _telemetry = new TelemetryLog(path, pipeline.ChannelCount);
                _currentRecording = path;
            }
            await controller.StartAsync();
            _isControlling = true;
            Info($"Controlling ({StiffnessMode}, threshold {(int)Configuration.Stiffness.Threshold})");
        }
        catch (Exception e)
        {
            _telemetry?.Finish();
            _telemetry = null;
            _currentRecording = null;
            Fail(e);
        }
        _isSwitching = false;
        RaiseState();
    }

    public async Task StopControlAsync()
    {
        if (_controller is not { } controller || !_isControlling) return;
        _isControlling = false;
        _isSwitching = true;
        RaiseState();
        await controller.StopAsync();
        if (_telemetry is { } telemetry)
        {
            try { telemetry.Finish(); Info($"Saved {Path.GetFileName(telemetry.Path)}"); }
            catch (Exception e) { Fail(e); }
        }
        _telemetry = null;
        _currentRecording = null;
        _isSwitching = false;
        Info("Stopped");
        RaiseState();
    }

    /// <summary>Runs on the control thread.</summary>
    private void Receive(ControlSample sample)
    {
        _latest = sample;
        Buffers?.Push(sample, Configuration);
        try { _telemetry?.Write(sample); }
        catch (ObjectDisposedException) { /* a tick that raced the end of the recording */ }
    }

    private void ResizeBuffers()
    {
        if (_source is not { } source || _pipeline is not { } pipeline || Buffers is not { } buffers) return;
        buffers.Resize(PlotWindow, source.SampleRate, pipeline.OutputRate, Configuration.UpdateRate);
        BuffersChanged?.Invoke();
    }

    public void RevealRecordings()
    {
        try
        {
            Directory.CreateDirectory(RecordingsDirectory);
            Process.Start(new ProcessStartInfo { FileName = RecordingsDirectory, UseShellExecute = true });
        }
        catch (Exception e) { Fail(e); }
    }
}
