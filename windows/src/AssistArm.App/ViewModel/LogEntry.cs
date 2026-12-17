namespace AssistArm.App;

public sealed record LogEntry(DateTime Time, string Text, bool IsError)
{
    public string TimeText => Time.ToString("HH:mm:ss");
}
