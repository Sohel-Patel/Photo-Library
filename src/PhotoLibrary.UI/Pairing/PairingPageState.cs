using System.Globalization;
using PhotoLibrary.Contracts.Devices;

namespace PhotoLibrary.UI.Pairing;

/// <summary>Where the "Connect a phone" page is.</summary>
public enum PairingStage
{
    /// <summary>No code yet. The page shows the steps and the "Show QR code" button (a code is made only after a click).</summary>
    NotStarted,

    /// <summary>A code is being made.</summary>
    Making,

    /// <summary>The QR code is shown and nobody has used it yet.</summary>
    Waiting,

    /// <summary>A phone used the code.</summary>
    Connected,

    /// <summary>The time is over and nobody used the code.</summary>
    Expired,

    /// <summary>The code was cancelled (for example a newer code was made in another tab).</summary>
    Replaced,

    /// <summary>No code could be made (no usable address, or the server cannot be reached). <see cref="PairingPageState.Message"/> says why.</summary>
    Problem,
}

/// <summary>
/// The rules of the "Connect a phone" page, in plain C# so they can be tested without a browser.
/// The page calls <see cref="ShowCodeAsync"/> when the person clicks, <see cref="TickAsync"/> about once a second (it
/// updates the minutes left, and asks the server every <see cref="PollSeconds"/> seconds whether a phone used the code),
/// <see cref="NotMeAsync"/> for "That was not me", and <see cref="LeaveAsync"/> when the page is closed.
/// The secret code is only inside <see cref="Link"/>; this class never writes it anywhere.
/// </summary>
public sealed class PairingPageState(PairingClient client, TimeProvider clock)
{
    /// <summary>How often the server is asked while the code is waiting.</summary>
    public const int PollSeconds = 2;

    private Guid? _codeId;
    private DateTimeOffset _lastPoll;
    private bool _polling;
    private int _generation;

    /// <summary>Raised whenever something the page shows has changed.</summary>
    public event Action? Changed;

    public PairingStage Stage { get; private set; } = PairingStage.NotStarted;

    /// <summary>The text of the QR code (a secret: only draw it as a picture, never show or log it). Null when there is no live code.</summary>
    public string? Link { get; private set; }

    /// <summary>The addresses a phone may try, in plain words, for a person who types the address instead.</summary>
    public IReadOnlyList<string> Addresses { get; private set; } = [];

    /// <summary>When the code stops working.</summary>
    public DateTimeOffset? ExpiresAt { get; private set; }

    /// <summary>The name the phone gave itself, once it is connected.</summary>
    public string? DeviceName { get; private set; }

    /// <summary>A short message for the person: the reason for <see cref="PairingStage.Problem"/>, or a problem with the last action. Null when all is well.</summary>
    public string? Message { get; private set; }

    /// <summary>"That was not me" was done: the phone is logged out.</summary>
    public bool PhoneLoggedOut { get; private set; }

    /// <summary>"That was not me" is being done.</summary>
    public bool IsLoggingOut { get; private set; }

    private Guid? _deviceId;

    /// <summary>Whole seconds left (0 when over, or when there is no code).</summary>
    public int SecondsLeft => ExpiresAt is { } end ? Math.Max(0, (int)Math.Ceiling((end - clock.GetUtcNow()).TotalSeconds)) : 0;

    /// <summary>The time left as the page shows it, for example "9:41".</summary>
    public string TimeLeftText
    {
        get
        {
            var seconds = SecondsLeft;
            return string.Create(CultureInfo.InvariantCulture, $"{seconds / 60}:{seconds % 60:00}");
        }
    }

    /// <summary>Makes a code and shows it. Also "Make a new code": the server cancels the person's older unused codes.</summary>
    public async Task ShowCodeAsync(CancellationToken cancellationToken)
    {
        if (Stage == PairingStage.Making)
        {
            return;
        }

        var generation = ++_generation;
        Stage = PairingStage.Making;
        Message = null;
        Link = null;
        DeviceName = null;
        _deviceId = null;
        PhoneLoggedOut = false;
        Raise();

        var outcome = await client.CreateCodeAsync(cancellationToken);
        if (generation != _generation)
        {
            return;
        }

        if (outcome is { Ok: true, Value: { } code })
        {
            _codeId = code.Id;
            Link = code.PairingLink;
            Addresses = code.Addresses;
            ExpiresAt = code.ExpiresAtUtc;
            _lastPoll = clock.GetUtcNow();
            Stage = PairingStage.Waiting;
        }
        else
        {
            _codeId = null;
            Stage = PairingStage.Problem;
            Message = outcome.CannotReach ? outcome.Message : (outcome.Message ?? "A code could not be made.");
        }

        Raise();
    }

    /// <summary>
    /// Called about once a second. While the code waits it draws the countdown again and, every <see cref="PollSeconds"/>
    /// seconds (and once more when the time is over), asks the server what happened to the code.
    /// </summary>
    public async Task TickAsync(CancellationToken cancellationToken)
    {
        if (Stage != PairingStage.Waiting || _codeId is not { } codeId)
        {
            return;
        }

        var now = clock.GetUtcNow();
        if (_polling || (now - _lastPoll).TotalSeconds < PollSeconds)
        {
            Raise(); // only the countdown changed
            return;
        }

        _polling = true;
        _lastPoll = now;
        var generation = _generation;
        try
        {
            var outcome = await client.GetStatusAsync(codeId, cancellationToken);
            if (generation != _generation || Stage != PairingStage.Waiting)
            {
                return;
            }

            if (outcome is { Ok: true, Value: { } status })
            {
                Message = null;
                Apply(status);
            }
            else if (outcome.CannotReach)
            {
                Message = "Cannot reach the server right now. Trying again...";
            }
            else
            {
                Message = outcome.Message;
            }
        }
        finally
        {
            _polling = false;
        }

        Raise();
    }

    private void Apply(PairingCodeStatusResponse status)
    {
        switch (status.State)
        {
            case PairingCodeStates.Used:
                Stage = PairingStage.Connected;
                DeviceName = string.IsNullOrWhiteSpace(status.DeviceName) ? "A phone" : status.DeviceName;
                _deviceId = status.DeviceId;
                Link = null; // a used code is worth nothing: do not keep it
                break;
            case PairingCodeStates.Expired:
                Stage = PairingStage.Expired;
                Link = null;
                break;
            case PairingCodeStates.Cancelled:
                Stage = PairingStage.Replaced;
                Link = null;
                break;
        }
    }

    /// <summary>"That was not me": the phone that used the code is logged out at once.</summary>
    public async Task NotMeAsync(CancellationToken cancellationToken)
    {
        if (Stage != PairingStage.Connected || _deviceId is not { } deviceId || IsLoggingOut || PhoneLoggedOut)
        {
            return;
        }

        IsLoggingOut = true;
        Message = null;
        Raise();

        var outcome = await client.LogOutDeviceAsync(deviceId, cancellationToken);
        IsLoggingOut = false;
        if (outcome.Ok || outcome.StatusCode == 404)
        {
            PhoneLoggedOut = true; // 404: it is gone already
        }
        else
        {
            Message = outcome.CannotReach ? outcome.Message : "The phone could not be logged out: " + outcome.Message;
        }

        Raise();
    }

    /// <summary>The page is closed: a code nobody used is cancelled (best effort; the few minutes of the code cover the rest).</summary>
    public async Task LeaveAsync()
    {
        _generation++;
        var waitingCode = Stage == PairingStage.Waiting ? _codeId : null;

        // The next visit starts clean: the page shows the steps and "Show QR code" again.
        Stage = PairingStage.NotStarted;
        Link = null;
        Message = null;
        DeviceName = null;
        _deviceId = null;
        _codeId = null;
        PhoneLoggedOut = false;
        IsLoggingOut = false;

        if (waitingCode is { } codeId)
        {
            try
            {
                await client.CancelCodeAsync(codeId, CancellationToken.None);
            }
            catch (Exception)
            {
                // The page is going away: nobody can be told. The code ends by itself.
            }
        }
    }

    private void Raise() => Changed?.Invoke();
}
