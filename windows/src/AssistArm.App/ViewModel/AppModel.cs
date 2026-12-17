using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Threading;
using AssistArm.Control;
using AssistArm.Delsys;
using AssistArm.Futaba;
using AssistArm.Model;
using AssistArm.Signal;

namespace AssistArm.App;

/// <summary>Everything the window binds to. Hardware and the control loop are owned here.</summary>
public sealed partial class AppModel : ObservableObject
{
    /// <summary>An error the window should show in a dialog.</summary>
    public event Action<string>? Alert;
    /// <summary>The plot buffers were created, resized or dropped.</summary>
    public event Action? BuffersChanged;

    private readonly Dispatcher _dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
    private readonly AppSettings _settings = AppSettings.Load();

    private void RaiseState()
    {
        foreach (var name in new[]
                 {
                     nameof(EmgConnected), nameof(ServoConnected), nameof(EmgDisconnected), nameof(ServoDisconnected), nameof(IsBusy),
                     nameof(CanCalibrate), nameof(CanControl), nameof(CanConnectEmg), nameof(CanConnectServo), nameof(CanDisconnectEmg),
                     nameof(CanDisconnectServo), nameof(NotControlling), nameof(EmgButtonText), nameof(ServoButtonText), nameof(IsCalibrating),
                     nameof(IsControlling), nameof(NotCalibrating), nameof(CalibrateText), nameof(HasRange), nameof(RangeText), nameof(ControlHint),
                     nameof(EmgDetail), nameof(ServoDetail), nameof(WindowTitle), nameof(IsDelsys), nameof(IsSerial), nameof(IsTcp),
                     nameof(ShowThreshold), nameof(ModeFooter), nameof(ModelName), nameof(ModelFooter), nameof(UsesCustomParameters),
                     nameof(BaseOpen), nameof(BaseButtonText), nameof(BaseDetail), nameof(CanToggleBase), nameof(CanManageSensors),
                     nameof(CanEditLicense), nameof(IsPairing), nameof(NotPairing), nameof(PairStatus), nameof(CanChooseSensors),
                 })
            Raise(name);
    }

    private void SaveSettings() => _settings.Save();

    // MARK: Persisted settings

    public EmgSourceKind[] EmgKinds { get; } = [EmgSourceKind.Delsys, EmgSourceKind.Synthetic];
    public ServoKind[] ServoKinds { get; } = [ServoKind.Serial, ServoKind.Tcp, ServoKind.Mock];
    public int[] SensorNumbers { get; } = Enumerable.Range(1, 16).ToArray();
    public StiffnessMode[] StiffnessModes { get; } = [StiffnessMode.Linear, StiffnessMode.Low, StiffnessMode.High, StiffnessMode.HighOrLow];
    public double[] PlotWindows { get; } = [2, 5, 10, 20];

    public EmgSourceKind EmgKind { get => _settings.EmgKind; set { _settings.EmgKind = value; SaveSettings(); Raise(); RaiseState(); } }
    public int FlexorSensor { get => _settings.FlexorSensor; set { _settings.FlexorSensor = value; SaveSettings(); Raise(); RefreshModeLists(); } }
    public int ExtensorSensor { get => _settings.ExtensorSensor; set { _settings.ExtensorSensor = value; SaveSettings(); Raise(); RefreshModeLists(); } }
    public string FlexorMode { get => _settings.FlexorMode; set { _settings.FlexorMode = value ?? ""; SaveSettings(); Raise(); } }
    public string ExtensorMode { get => _settings.ExtensorMode; set { _settings.ExtensorMode = value ?? ""; SaveSettings(); Raise(); } }
    public ServoKind ServoKind { get => _settings.ServoKind; set { _settings.ServoKind = value; SaveSettings(); Raise(); RaiseState(); } }
    public string SerialPort { get => _settings.SerialPort; set { _settings.SerialPort = value ?? ""; SaveSettings(); Raise(); RaiseState(); } }
    public string BridgeHost { get => _settings.BridgeHost; set { _settings.BridgeHost = value; SaveSettings(); Raise(); } }
    public int BridgePort { get => _settings.BridgePort; set { _settings.BridgePort = value; SaveSettings(); Raise(); } }
    public bool RecordTelemetry { get => _settings.RecordTelemetry; set { _settings.RecordTelemetry = value; SaveSettings(); Raise(); } }

    public double PlotWindow
    {
        get => _settings.PlotWindow;
        set { _settings.PlotWindow = value; SaveSettings(); Raise(); ResizeBuffers(); }
    }

    public ControlConfiguration Configuration => _settings.Configuration;

    /// <summary>Call after changing anything inside <see cref="Configuration"/>.</summary>
    private void ConfigurationChanged([CallerMemberName] string? name = null)
    {
        SaveSettings();
        _controller?.Update(Configuration);
        Raise(name);
        RaiseState();
    }

    public byte LeftServoId { get => Configuration.LeftServoId; set { Configuration.LeftServoId = value; ConfigurationChanged(); } }
    public byte RightServoId { get => Configuration.RightServoId; set { Configuration.RightServoId = value; ConfigurationChanged(); } }
    public StiffnessMode StiffnessMode { get => Configuration.Stiffness.Mode; set { Configuration.Stiffness.Mode = value; ConfigurationChanged(); } }
    public double Threshold { get => Configuration.Stiffness.Threshold; set { Configuration.Stiffness.Threshold = Math.Round(value); ConfigurationChanged(); Raise(nameof(ThresholdText)); } }
    public string ThresholdText => $"Threshold {(int)Configuration.Stiffness.Threshold}";
    public double AngleLimitDegrees { get => Configuration.AngleLimitDegrees; set { Configuration.AngleLimitDegrees = value; ConfigurationChanged(); BuffersChanged?.Invoke(); } }
    public double UnitsPerDegree { get => Configuration.UnitsPerDegree; set { Configuration.UnitsPerDegree = value; ConfigurationChanged(); } }
    public double UpdateRate { get => Configuration.UpdateRate; set { Configuration.UpdateRate = value; ConfigurationChanged(); } }
    public double GoalUpdateRate { get => Configuration.GoalUpdateRate; set { Configuration.GoalUpdateRate = value; ConfigurationChanged(); } }
    public byte MaxTorquePercent { get => Configuration.MaxTorquePercent; set { Configuration.MaxTorquePercent = value; ConfigurationChanged(); } }
    public bool MirrorRight { get => Configuration.MirrorRight; set { Configuration.MirrorRight = value; ConfigurationChanged(); } }
    public bool LegacyScaling { get => Configuration.Stiffness.LegacyScaling; set { Configuration.Stiffness.LegacyScaling = value; ConfigurationChanged(); } }

    public ActivationRange? Range
    {
        get => _settings.Range;
        private set
        {
            _settings.Range = value;
            SaveSettings();
            if (value is not null) _controller?.Update(value);
            Raise();
            RaiseState();
            BuffersChanged?.Invoke();
        }
    }

    // MARK: Delsys licence (kept in its own file, outside the settings and the repository)

    private string _delsysKey = "";
    private string _delsysLicense = "";
    public string DelsysKey { get => _delsysKey; set { _delsysKey = value ?? ""; Raise(); } }
    public string DelsysLicense { get => _delsysLicense; set { _delsysLicense = value ?? ""; Raise(); } }
    public string LicensePath => DelsysCredentials.DefaultPath;

    public void SaveLicense()
    {
        try
        {
            new DelsysCredentials(DelsysKey.Trim(), DelsysLicense.Trim()).Save();
            Info($"Delsys licence saved to {LicensePath}");
        }
        catch (Exception e) { Fail(e); }
    }

    // MARK: Live state

    private Phase _emgPhase = Phase.Disconnected, _servoPhase = Phase.Disconnected;
    private bool _isCalibrating, _isControlling, _isSwitching;
    private double _calibrationElapsed;
    private ActivationRange? _liveRange;
    private ServoSetup.ZeroResult? _zero;
    private string _sourceName = "", _sourceDetail = "", _servoName = "";
    private string? _currentRecording;
    private volatile ControlSample? _latest;

    public ObservableCollection<LogEntry> Log { get; } = [];
    public ObservableCollection<string> SerialPorts { get; } = [];
    /// <summary>Sensors paired with the base, as of the last scan.</summary>
    public ObservableCollection<DelsysSensor> Sensors { get; } = [];
    public ObservableCollection<string> FlexorModes { get; } = [];
    public ObservableCollection<string> ExtensorModes { get; } = [];

    private bool _baseOpen, _baseBusy, _isPairing;
    private string _pairStatus = "";
    private string _pairNumberText = "";
    private DelsysSensor? _selectedSensor;
    private CancellationTokenSource? _pairCancel;
    private int? _identifying;

    public DelsysSensor? SelectedSensor { get => _selectedSensor; set { _selectedSensor = value; Raise(); } }
    public string PairNumberText { get => _pairNumberText; set { _pairNumberText = value ?? ""; Raise(); } }
    public bool BaseOpen => _baseOpen;
    public bool IsPairing => _isPairing;
    public bool NotPairing => !_isPairing;
    public string PairStatus => _pairStatus;
    public bool CanToggleBase => !_baseBusy && _emgPhase != Phase.Connecting && !IsBusy;
    /// <summary>Sensors can be scanned, paired, removed and identified while the base is open and not streaming.</summary>
    public bool CanManageSensors => _baseOpen && !_baseBusy && _emgPhase == Phase.Disconnected;
    public bool CanChooseSensors => _emgPhase == Phase.Disconnected;
    public bool CanEditLicense => !_baseOpen && !_baseBusy;
    public string BaseButtonText => _baseBusy && !_baseOpen ? "Opening…" : _baseOpen ? "Close base" : "Open base";

    public string BaseDetail
    {
        get
        {
            if (!_baseOpen || _session is not { } session) return "The Trigno base connects to this PC by USB. No Delsys program needs to be running; close the Trigno Control Utility and Trigno Discover, because only one program can use the base.";
            string firmware = session.BaseInfo.FirstOrDefault(kv => kv.Key.Contains("firmware", StringComparison.OrdinalIgnoreCase)).Value ?? "";
            return $"{session.DeviceName}" + (firmware.Length > 0 ? $" · firmware {firmware}" : "") +
                   $" · {Sensors.Count} of {session.SupportedSlots} sensor slots paired";
        }
    }

    private DelsysSession? _session;
    private IEmgSource? _source;
    private QuasiTensionPipeline? _pipeline;
    private ActivationCalibrator? _calibrator;
    private IServoDriver? _servo;
    private AssistController? _controller;
    private TelemetryLog? _telemetry;
    private DispatcherTimer? _calibrationTimer;
    private JointEstimator _estimator;

    public PlotBuffers? Buffers { get; private set; }
    public ControlSample? Latest => _latest;
    public JointEstimator Estimator => _estimator;

    public Phase EmgPhase => _emgPhase;
    public Phase ServoPhase => _servoPhase;
    public bool EmgConnected => _emgPhase == Phase.Connected;
    public bool ServoConnected => _servoPhase == Phase.Connected;
    public bool EmgDisconnected => _emgPhase == Phase.Disconnected;
    public bool ServoDisconnected => _servoPhase == Phase.Disconnected;
    public bool IsCalibrating => _isCalibrating;
    public bool IsControlling => _isControlling;
    public bool NotCalibrating => !_isCalibrating;
    public bool NotControlling => !_isControlling;
    public bool IsBusy => _isCalibrating || _isControlling;
    /// <summary>Data is flowing into the plot buffers, so the plots should redraw.</summary>
    public bool IsStreaming => EmgConnected;
    public bool CanCalibrate => EmgConnected && !_isControlling && !_isSwitching;
    public bool CanControl => EmgConnected && ServoConnected && Range is not null && !_isCalibrating && !_isSwitching;
    public bool CanConnectEmg => _emgPhase == Phase.Disconnected;
    public bool CanDisconnectEmg => EmgConnected && !IsBusy;
    public bool CanConnectServo => _servoPhase == Phase.Disconnected && (ServoKind != ServoKind.Serial || SerialPort.Length > 0);
    public bool CanDisconnectServo => ServoConnected && !_isControlling;
    public bool IsDelsys => EmgKind == EmgSourceKind.Delsys;
    public bool IsSerial => ServoKind == ServoKind.Serial;
    public bool IsTcp => ServoKind == ServoKind.Tcp;
    public bool HasRange => Range is not null || _liveRange is not null;
    public bool ShowThreshold => StiffnessMode is StiffnessMode.HighOrLow or StiffnessMode.Linear;
    public bool UsesCustomParameters => _settings.ParamEqPath.Length > 0 || _settings.ParamTrqPath.Length > 0;

    public string EmgButtonText => (_emgPhase, IsDelsys) switch
    {
        (Phase.Connecting, _) => "Connecting…",
        (Phase.Connected, true) => "Stop streaming",
        (Phase.Connected, false) => "Disconnect",
        (_, true) => "Start streaming",
        _ => "Connect",
    };
    public string ServoButtonText => _servoPhase switch { Phase.Connecting => "Zeroing…", Phase.Connected => "Disconnect", _ => "Connect & zero" };
    public string CalibrateText => _isCalibrating ? $"Stop ({_calibrationElapsed:F0} s)" : "Calibrate";
    public string WindowTitle => EmgConnected ? $"Assist Arm — {_sourceName}" : "Assist Arm — not connected";
    public string EmgDetail => EmgConnected ? _sourceDetail : "";

    public string ServoDetail
    {
        get
        {
            if (_zero is null) return "Futaba RS servos at 115200 bps. Connect drives both to 0° and records the resting angles.";
            string temperature = _zero.Left.Temperature is short t ? $" · {t} °C" : "";
            return $"Zero: L {_zero.Left.PositionDegrees:F1}°, R {_zero.Right.PositionDegrees:F1}° · {_zero.Left.Volts:F1} V{temperature}";
        }
    }

    public string RangeText
    {
        get
        {
            var r = _isCalibrating ? _liveRange : Range;
            if (r is null) return "";
            string[] names = ["Flexor", "Extensor"];
            return string.Join("\n", Enumerable.Range(0, r.ChannelCount).Select(ch =>
                $"{(ch < names.Length ? names[ch] : $"Channel {ch + 1}")}:  {r.Minimum[ch]:G3} … {r.Maximum[ch]:G3}"));
        }
    }

    public string ControlHint =>
        !CanControl && !_isControlling ? "Needs an EMG source, a servo link and a calibrated range."
        : _currentRecording is not null ? $"Recording {Path.GetFileName(_currentRecording)}" : "";

    public string ModeFooter => StiffnessMode switch
    {
        StiffnessMode.Linear => "Servo compliance follows joint stiffness from the threshold up to 100.",
        StiffnessMode.Low => "Servos stay soft (compliance 0xFF).",
        StiffnessMode.High => "Servos stay stiff (compliance 0x32).",
        _ => "Soft below the threshold, stiff at or above it, like the legacy demo.",
    };

    public string ModelName => UsesCustomParameters
        ? Path.GetFileName(Path.GetDirectoryName(_settings.ParamEqPath) ?? "") : "Built-in (legacy demo)";

    public string ModelFooter
    {
        get
        {
            var s = _estimator.Summary;
            return $"Subject's param_eq.txt and param_trq.txt. Equilibrium at rest {s.AtRest:F1}°, flexor only {s.PerMuscle[0]:F1}°, extensor only {s.PerMuscle[1]:F1}°.";
        }
    }

    public static string RecordingsDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "AssistArm", "Recordings");

    public AppModel()
    {
        _estimator = JointEstimator.LegacyDefault();
        if (UsesCustomParameters)
        {
            try { _estimator = JointEstimator.FromFiles(_settings.ParamEqPath, _settings.ParamTrqPath); }
            catch (Exception e)
            {
                _settings.ParamEqPath = _settings.ParamTrqPath = "";
                Info($"Saved model parameters could not be loaded ({e.Message}); using the built-in set.", isError: true);
            }
        }
        // Zero offsets are per power-up, not per launch.
        Configuration.ZeroLeft = 0;
        Configuration.ZeroRight = 0;
        try
        {
            if (DelsysCredentials.Load() is { } saved) { _delsysKey = saved.Key; _delsysLicense = saved.License; }
        }
        catch (Exception e) { Info(e.Message, isError: true); }
        RefreshSerialPorts();
    }

    // MARK: Log

    public void Info(string text, bool isError = false)
    {
        Log.Insert(0, new LogEntry(DateTime.Now, text, isError));
        while (Log.Count > 300) Log.RemoveAt(Log.Count - 1);
    }

    public void Fail(Exception error)
    {
        string text = error is AggregateException { InnerException: { } inner } ? inner.Message : error.Message;
        Info(text, isError: true);
        Alert?.Invoke(text);
    }

    /// <summary>Stop everything before the window closes, so the servos are not left powered.</summary>
    public async Task ShutdownAsync()
    {
        try
        {
            if (EmgConnected) await DisconnectEmgAsync();
            if (BaseOpen) await CloseBaseAsync();
            if (ServoConnected) await DisconnectServoAsync();
        }
        catch (Exception)
        {
            // Closing anyway.
        }
    }
}
