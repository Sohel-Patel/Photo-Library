using PhotoLibrary.Contracts.Admin;

namespace PhotoLibrary.UI.Admin;

/// <summary>
/// The part "Phone connections" of the Users page (task 5.4): the phones that still need the update, and the address where other devices at home open
/// this web page. It only shows; there is nothing to switch.
/// </summary>
public sealed class PhoneConnectionsState(AdminClient client)
{
    public event Action? Changed;

    /// <summary>What the server said last. Null until it is read, and for an older server that does not know the question.</summary>
    public EncryptionResponse? Current { get; private set; }

    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        if (await client.GetEncryptionAsync(cancellationToken) is { Ok: true, Value: { } now })
        {
            Current = now;
        }

        Changed?.Invoke();
    }
}

/// <summary>The words of that part, in plain C# so they can be tested.</summary>
public static class PhoneConnectionTexts
{
    public const string Title = "Phones that still need the update";

    public const string AllUpdated = "Every connected phone uses an encrypted connection.";

    public const string Hint =
        "An app older than version 0.6 cannot connect to this server any more: it says \"Update the app\". Its login and its photos stay. "
        + "A phone leaves this list some minutes after its new app has connected.";

    public const string NeedsUpdate = "Needs the update";

    public const string WebTitle = "Open this page on other devices at home";

    public const string WebHint =
        "Use this secure address. The browser will show a warning, because your server makes its own security certificate. "
        + "Go on only at home, on your own Wi-Fi.";
}
