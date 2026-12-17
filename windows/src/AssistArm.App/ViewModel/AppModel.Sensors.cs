using System.Collections.ObjectModel;
using System.Diagnostics;
using AssistArm.Delsys;

namespace AssistArm.App;

// The Trigno base and its sensors, through the Delsys API.
public sealed partial class AppModel
{
    // MARK: Trigno base and sensors (Delsys API)

    private void ShowSensors(IReadOnlyList<DelsysSensor> sensors)
    {
        int? selected = _selectedSensor?.PairNumber;
        Sensors.Clear();
        foreach (var sensor in sensors) Sensors.Add(sensor);
        SelectedSensor = Sensors.FirstOrDefault(s => s.PairNumber == selected);
        RefreshModeLists();
        Raise(nameof(BaseDetail));
    }

    private void RefreshModeLists()
    {
        void Fill(ObservableCollection<string> list, int pairNumber)
        {
            list.Clear();
            list.Add(""); // keep the sensor's current mode
            foreach (var mode in Sensors.FirstOrDefault(s => s.PairNumber == pairNumber)?.SampleModes ?? []) list.Add(mode);
        }
        Fill(FlexorModes, FlexorSensor);
        Fill(ExtensorModes, ExtensorSensor);
        Raise(nameof(FlexorMode));
        Raise(nameof(ExtensorMode));
    }

    /// <summary>Run one blocking Delsys operation off the UI thread, with the sensor buttons disabled meanwhile.</summary>
    private async Task<bool> WithBaseAsync(Func<DelsysSession, Task> work)
    {
        if (_session is not { } session || _baseBusy) return false;
        _baseBusy = true;
        RaiseState();
        try
        {
            await Task.Run(() => work(session));
            return true;
        }
        catch (Exception e)
        {
            Fail(e);
            return false;
        }
        finally
        {
            _baseBusy = false;
            RaiseState();
        }
    }

    public async Task OpenBaseAsync()
    {
        if (_baseOpen || _baseBusy) return;
        _baseBusy = true;
        RaiseState();
        DelsysSession? session = null;
        try
        {
            session = new DelsysSession(new DelsysCredentials(DelsysKey.Trim(), DelsysLicense.Trim()));
            session.Debug += text => Debug.WriteLine("[delsys] " + text);
            var opened = session;
            var sensors = await Task.Run(async () =>
            {
                opened.Open();
                return await opened.ScanAsync();
            });
            _session = session;
            _baseOpen = true;
            ShowSensors(sensors);
            Info($"{session.DeviceName}: {sensors.Count} paired sensor{(sensors.Count == 1 ? "" : "s")} found");
        }
        catch (Exception e)
        {
            if (session is not null) await Task.Run(session.Dispose);
            Fail(e);
        }
        _baseBusy = false;
        RaiseState();
    }

    public async Task CloseBaseAsync()
    {
        if (!_baseOpen) return;
        if (EmgConnected) await DisconnectEmgAsync();
        CancelPairing();
        var session = _session;
        _session = null;
        _baseOpen = false;
        Sensors.Clear();
        RefreshModeLists();
        if (session is not null) await Task.Run(session.Dispose);
        Info("Trigno base closed");
        RaiseState();
    }

    public async Task RescanAsync()
    {
        IReadOnlyList<DelsysSensor> sensors = [];
        if (await WithBaseAsync(async session => sensors = await session.ScanAsync()))
        {
            ShowSensors(sensors);
            Info($"Scan found {sensors.Count} paired sensor{(sensors.Count == 1 ? "" : "s")}");
        }
    }

    /// <summary>Pair a new sensor under the number typed into the pairing box, then rescan.</summary>
    public async Task PairAsync()
    {
        if (!int.TryParse(PairNumberText.Trim(), out int number) || number < 1)
        {
            Fail(new DelsysException("Enter the number to pair the sensor as (1 or higher)."));
            return;
        }
        var cancel = _pairCancel = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        _isPairing = true;
        _pairStatus = $"Waiting for sensor {number}: hold the sensor's button until its light signals pairing (60 s)…";
        RaiseState();
        bool paired = false;
        IReadOnlyList<DelsysSensor> sensors = [];
        bool ran = await WithBaseAsync(async session =>
        {
            paired = await session.PairAsync(number, cancel.Token);
            if (paired) sensors = await session.ScanAsync();
        });
        _isPairing = false;
        _pairCancel = null;
        _pairStatus = "";
        if (ran && paired)
        {
            ShowSensors(sensors);
            PairNumberText = "";
            Info($"Sensor {number} paired");
        }
        else if (ran)
        {
            Info($"No sensor asked to pair as number {number}", isError: true);
        }
        RaiseState();
    }

    public void CancelPairing() => _pairCancel?.Cancel();

    public async Task RemoveSelectedSensorAsync()
    {
        if (SelectedSensor is not { } sensor) return;
        IReadOnlyList<DelsysSensor> sensors = [];
        if (await WithBaseAsync(session => { session.Remove(sensor.PairNumber); sensors = session.Sensors; return Task.CompletedTask; }))
        {
            ShowSensors(sensors);
            Info($"Sensor {sensor.PairNumber} removed");
        }
    }

    /// <summary>Flash the selected sensor's light for a few seconds.</summary>
    public async Task IdentifySelectedSensorAsync()
    {
        if (SelectedSensor is not { } sensor || _identifying is not null) return;
        _identifying = sensor.PairNumber;
        if (await WithBaseAsync(session => { session.Identify(sensor.PairNumber, true); return Task.CompletedTask; }))
        {
            Info($"Sensor {sensor.PairNumber} is flashing");
            await Task.Delay(TimeSpan.FromSeconds(5));
            await WithBaseAsync(session => { session.Identify(sensor.PairNumber, false); return Task.CompletedTask; });
        }
        _identifying = null;
    }

    public async Task DisconnectEmgAsync()
    {
        if (_isControlling) await StopControlAsync();
        if (_isCalibrating) await StopCalibrationAsync();
        if (_pipeline is { } pipeline) await pipeline.StopAsync();
        await DropEmgAsync();
        _emgPhase = Phase.Disconnected;
        _latest = null;
        Info("EMG source disconnected");
        RaiseState();
    }
}
