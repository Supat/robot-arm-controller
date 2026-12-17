using AssistArm.Control;
using AssistArm.Delsys;

namespace AssistArm.App;

// Connecting and disconnecting the EMG stream.
public sealed partial class AppModel
{
    // MARK: EMG source

    public async Task ConnectEmgAsync()
    {
        if (_emgPhase != Phase.Disconnected) return;
        _emgPhase = Phase.Connecting;
        RaiseState();
        try
        {
            IEmgSource source;
            if (EmgKind == EmgSourceKind.Synthetic)
            {
                source = new SyntheticEmgSource();
                _sourceDetail = "Two simulated muscles that take turns contracting.";
            }
            else
            {
                if (!_baseOpen)
                {
                    _emgPhase = Phase.Disconnected;
                    await OpenBaseAsync();
                    if (!_baseOpen) { RaiseState(); return; }
                    _emgPhase = Phase.Connecting;
                    RaiseState();
                }
                var session = _session!;
                int flexor = FlexorSensor, extensor = ExtensorSensor;
                string flexorMode = FlexorMode.Trim(), extensorMode = ExtensorMode.Trim();
                // The API blocks while it talks to the base, so keep it off the UI thread.
                source = await Task.Run(() => session.CreateSourceAsync(flexor, extensor, flexorMode, extensorMode));
                ShowSensors(session.Sensors);
                _sourceDetail = $"Streaming sensors {flexor} (flexor) and {extensor} (extensor) · EMG {source.SampleRate:F0} Hz";
                Info($"{session.DeviceName}: sensors {flexor} (flexor) and {extensor} (extensor), {source.SampleRate:F0} Hz");
            }
            _source = source;
            _sourceName = source.Name;
            var pipeline = new QuasiTensionPipeline(source);
            _pipeline = pipeline;
            var buffers = new PlotBuffers(source.ChannelCount, source.SampleRate, pipeline.OutputRate, Configuration.UpdateRate, PlotWindow);
            Buffers = buffers;
            pipeline.AddRawSink(buffers.Emg.Push);
            pipeline.AddQuasiTensionSink(sample =>
            {
                // Plot normalised activation once a range exists, raw quasi-tension before.
                var range = _settings.Range;
                var values = range is not null && range.ChannelCount == sample.Values.Length ? range.Normalize(sample.Values) : sample.Values;
                Span<float> row = stackalloc float[values.Length];
                for (int i = 0; i < values.Length; i++) row[i] = (float)values[i];
                buffers.Activation.Push(row);
            });
            _calibrator = new ActivationCalibrator(pipeline);
            _controller = null;
            // Stream for as long as the source is connected. Calibration and control then only
            // join the running stream instead of stopping and restarting the base between them.
            await pipeline.StartAsync();
            _emgPhase = Phase.Connected;
            Info($"EMG source ready: {source.Name}");
            BuffersChanged?.Invoke();
        }
        catch (Exception e)
        {
            await DropEmgAsync();
            _emgPhase = Phase.Disconnected;
            Fail(e);
        }
        RaiseState();
    }

    /// <summary>Forget the stream. The base stays open so sensors can be managed again.</summary>
    private async Task DropEmgAsync()
    {
        _pipeline = null;
        _calibrator = null;
        _controller = null;
        _source = null;
        Buffers = null;
        if (_session is { IsOpen: true } session)
        {
            try
            {
                await Task.Run(session.ReleaseAsync);
                ShowSensors(session.Sensors);
            }
            catch (Exception e) { Info($"Releasing the Trigno stream: {e.Message}", isError: true); }
        }
        BuffersChanged?.Invoke();
    }
}
