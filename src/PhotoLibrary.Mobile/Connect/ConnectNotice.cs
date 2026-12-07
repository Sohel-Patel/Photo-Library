namespace PhotoLibrary.Mobile.Connect;

/// <summary>A message for the Connect screen: why the person was sent there (for example "another server answers at this address").</summary>
public sealed class ConnectNotice
{
    public string? Text { get; private set; }

    /// <summary>Raised after <see cref="Show"/>, so a Connect screen that is already open shows the new message.</summary>
    public event Action? Changed;

    /// <summary>Shows this message on the Connect screen; null removes it.</summary>
    public void Show(string? text)
    {
        Text = text;
        Changed?.Invoke();
    }
}
