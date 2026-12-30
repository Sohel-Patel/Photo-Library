using PhotoLibrary.Contracts.Admin;

namespace PhotoLibrary.UI.Admin;

/// <summary>
/// The part "Phone connections" of the Users page (task 5.4g): which phones are encrypted, and the switch "Only encrypted connections for
/// phones". A button asks first (<see cref="AskAsync"/>); only <see cref="ConfirmAsync"/> changes something, and then the server is read again.
/// </summary>
public sealed class PhoneConnectionsState(AdminClient client)
{
    public event Action? Changed;

    /// <summary>What the server said last. Null until it is read, and for an older server that does not know the question.</summary>
    public EncryptionResponse? Current { get; private set; }

    /// <summary>The question "Turn it on?" (or off) is open.</summary>
    public bool IsAsking { get; private set; }

    public bool Busy { get; private set; }

    /// <summary>Why the last change did not work, or null.</summary>
    public string? Error { get; private set; }

    /// <summary>The phones that would be refused if the switch were on now.</summary>
    public IReadOnlyList<PhoneConnection> NotEncrypted => [.. (Current?.Phones ?? []).Where(p => !p.IsEncrypted)];

    /// <summary>The switch can always be turned off, but only be turned on while the encrypted port answers.</summary>
    public bool CanChange => Current is { } now && !Busy && (now.OnlyEncrypted || now.IsRunning);

    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        if (await client.GetEncryptionAsync(cancellationToken) is { Ok: true, Value: { } now })
        {
            Current = now;
        }

        Raise();
    }

    /// <summary>Reads the list again first, so the question names the phones as they are now and not as they were when the page opened.</summary>
    public async Task AskAsync(CancellationToken cancellationToken)
    {
        if (!CanChange)
        {
            return;
        }

        Error = null;
        Busy = true;
        Raise();
        var fresh = await client.GetEncryptionAsync(cancellationToken);
        Busy = false;
        if (fresh is { Ok: true, Value: { } now })
        {
            Current = now;
            IsAsking = CanChange;
        }
        else
        {
            Error = fresh.Message ?? "The list of phones could not be read.";
        }

        Raise();
    }

    public void Cancel()
    {
        IsAsking = false;
        Raise();
    }

    public async Task ConfirmAsync(CancellationToken cancellationToken)
    {
        if (!IsAsking || Busy || Current is not { } now)
        {
            return;
        }

        Busy = true;
        IsAsking = false;
        Raise();
        var outcome = await client.SetOnlyEncryptedAsync(!now.OnlyEncrypted, cancellationToken);
        Error = outcome.Ok ? null : outcome.Message ?? "That did not work.";
        Busy = false;
        await LoadAsync(cancellationToken);
    }

    private void Raise() => Changed?.Invoke();
}

/// <summary>The words of that part, in plain C# so they can be tested.</summary>
public static class PhoneConnectionTexts
{
    public const string Title = "Only encrypted connections for phones";

    public const string Hint =
        "Turn this on when every phone has been encrypted for 14 days. Then nobody on your Wi-Fi can read what the phones send.";

    public const string NotRunning = "This cannot be turned on now, because encrypted connections are not running on this server.";

    public const string TurnOnTitle = "Accept only encrypted connections?";

    public const string TurnOffTitle = "Accept other connections again?";

    public const string TurnOffMessage =
        "Phones without encryption can connect again, and other computers at home can open this web page again. Phones that are encrypted stay encrypted.";

    public static string Status(PhoneConnection phone) => phone.IsEncrypted ? "Encrypted" : "Not encrypted: update the app";

    public static string TurnOnMessage(IReadOnlyList<PhoneConnection> notEncrypted, int httpPort)
    {
        var phones = notEncrypted.Count switch
        {
            0 => "Every phone is encrypted now.",
            1 => "1 phone is not encrypted yet. It cannot connect or back up until its app is updated. Its login and its photos stay.",
            var many => $"{many} phones are not encrypted yet. They cannot connect or back up until their app is updated. Their logins and photos stay.",
        };
        return $"{phones} Other computers at home cannot open this web page any more. On the server PC it always opens: http://localhost:{httpPort}";
    }
}
