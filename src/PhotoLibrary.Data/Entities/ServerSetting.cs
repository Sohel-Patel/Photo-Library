namespace PhotoLibrary.Data.Entities;

/// <summary>A simple key/value setting, such as the choices made in the setup wizard.</summary>
public class ServerSetting
{
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
}
