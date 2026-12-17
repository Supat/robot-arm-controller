using AssistArm.Control;
using AssistArm.Futaba;

namespace AssistArm.App;

// The servo link.
public sealed partial class AppModel
{
    // MARK: Servo

    public void RefreshSerialPorts()
    {
        var ports = SerialServoTransport.AvailablePorts();
        SerialPorts.Clear();
        foreach (var p in ports) SerialPorts.Add(p);
        if (SerialPort.Length == 0 || !ports.Contains(SerialPort)) SerialPort = ports.FirstOrDefault() ?? SerialPort;
    }

    public async Task ConnectServoAsync()
    {
        if (_servoPhase != Phase.Disconnected) return;
        _servoPhase = Phase.Connecting;
        RaiseState();
        IServoDriver? driver = null;
        try
        {
            driver = ServoKind switch
            {
                ServoKind.Mock => new MockServoDriver(),
                ServoKind.Tcp => new FutabaRsServoDriver(new TcpServoTransport(BridgeHost.Trim(), BridgePort)),
                _ => new FutabaRsServoDriver(new SerialServoTransport(SerialPort)),
            };
            var opened = driver;
            var configuration = Configuration.Clone();
            Info($"Opening servo link: {driver.Name}. Zeroing…");
            var result = await Task.Run(() =>
            {
                opened.Open();
                return ServoSetup.Zero(opened, configuration);
            });
            _zero = result;
            Configuration.ZeroLeft = result.Left.Position;
            Configuration.ZeroRight = result.Right.Position;
            SaveSettings();
            _servo = driver;
            _servoName = driver.Name;
            _controller = null;
            _servoPhase = Phase.Connected;
            Info($"Servos zeroed: left {result.Left.PositionDegrees:F1}°, right {result.Right.PositionDegrees:F1}° ({result.Left.Volts:F1} V)");
        }
        catch (Exception e)
        {
            if (driver is not null) await Task.Run(driver.Close);
            _servoPhase = Phase.Disconnected;
            Fail(e);
        }
        RaiseState();
    }

    public async Task DisconnectServoAsync()
    {
        if (_isControlling) await StopControlAsync();
        if (_servo is { } servo) await Task.Run(servo.Close);
        _servo = null;
        _controller = null;
        _zero = null;
        _servoPhase = Phase.Disconnected;
        Info("Servo link closed");
        RaiseState();
    }
}
