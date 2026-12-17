using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using AssistArm.Control;
using AssistArm.Signal;

namespace AssistArm.App;

[JsonConverter(typeof(JsonStringEnumConverter<EmgSourceKind>))]
public enum EmgSourceKind { Delsys, Synthetic }

[JsonConverter(typeof(JsonStringEnumConverter<ServoKind>))]
public enum ServoKind { Serial, Tcp, Mock }

public enum Phase { Disconnected, Connecting, Connected }

/// <summary>What is saved between launches (%APPDATA%\AssistArm\settings.json).</summary>
public sealed class AppSettings
{
    public EmgSourceKind EmgKind { get; set; } = EmgSourceKind.Delsys;
    public int FlexorSensor { get; set; } = 1;
    public int ExtensorSensor { get; set; } = 2;
    /// <summary>Sample mode names; empty keeps the sensor's current mode.</summary>
    public string FlexorMode { get; set; } = "";
    public string ExtensorMode { get; set; } = "";
    public ServoKind ServoKind { get; set; } = ServoKind.Serial;
    public string SerialPort { get; set; } = "";
    public string BridgeHost { get; set; } = "192.168.1.60";
    public int BridgePort { get; set; } = 5000;
    public ControlConfiguration Configuration { get; set; } = new();
    public ActivationRange? Range { get; set; }
    public bool RecordTelemetry { get; set; } = true;
    public double PlotWindow { get; set; } = 5;
    /// <summary>Paths of the subject's parameter files; empty means the built-in legacy set.</summary>
    public string ParamEqPath { get; set; } = "";
    public string ParamTrqPath { get; set; } = "";

    public static string FilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AssistArm", "settings.json");

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath)) return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Json) ?? new AppSettings();
        }
        catch (Exception)
        {
            // A damaged settings file should not stop the app from starting.
        }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
        }
        catch (Exception)
        {
            // Settings are a convenience; failing to save them is not worth an alert.
        }
    }
}
