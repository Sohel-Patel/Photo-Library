namespace PhotoLibrary.Contracts.Devices;

/// <summary>The states a pairing code can be in.</summary>
public static class PairingCodeStates
{
    /// <summary>Made, not used yet, not expired.</summary>
    public const string Waiting = "Waiting";

    /// <summary>A phone used it. The answer then has the phone's name and device id.</summary>
    public const string Used = "Used";

    /// <summary>Not used and the time is over.</summary>
    public const string Expired = "Expired";

    /// <summary>Not used and cancelled (a newer code was made, the page was left, or the person cancelled).</summary>
    public const string Cancelled = "Cancelled";
}

/// <summary>Answer of <c>GET /api/v1/devices/pairing-codes/{id}</c>. The web page asks every few seconds while the code is waiting.</summary>
/// <param name="State">One of <see cref="PairingCodeStates"/>.</param>
/// <param name="DeviceId">The phone that used the code (only when <see cref="PairingCodeStates.Used"/>). "That was not me" uses it.</param>
/// <param name="DeviceName">The name that phone gave itself, for example "Galaxy S21 FE" (only when used).</param>
/// <param name="ExpiresAtUtc">When the code stops working.</param>
public sealed record PairingCodeStatusResponse(string State, Guid? DeviceId, string? DeviceName, DateTimeOffset ExpiresAtUtc);
