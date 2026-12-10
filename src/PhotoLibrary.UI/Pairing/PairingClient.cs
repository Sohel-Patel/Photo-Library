using System.Net.Http.Json;
using PhotoLibrary.Contracts.Devices;
using PhotoLibrary.UI.Setup;

namespace PhotoLibrary.UI.Pairing;

/// <summary>
/// The API calls of the "Connect a phone" page: make a one-time code, ask what happened to it, cancel it, and log a
/// phone out again ("That was not me"). Every call gives an <see cref="ApiOutcome"/>: a call that cannot reach the
/// server does not throw.
/// </summary>
public sealed class PairingClient(HttpClient http)
{
    /// <summary>Makes a new code (and cancels my older unused ones). 409 means: no address a phone could use.</summary>
    public Task<ApiOutcome<PairingCodeResponse>> CreateCodeAsync(CancellationToken cancellationToken) =>
        ApiOutcome.SendAsync<PairingCodeResponse>(
            () => http.PostAsync("api/v1/devices/pairing-codes", content: null, cancellationToken), cancellationToken);

    /// <summary>Waiting, used (with the phone's name), expired or cancelled.</summary>
    public Task<ApiOutcome<PairingCodeStatusResponse>> GetStatusAsync(Guid codeId, CancellationToken cancellationToken) =>
        ApiOutcome.SendAsync<PairingCodeStatusResponse>(
            () => http.GetAsync($"api/v1/devices/pairing-codes/{codeId:D}", cancellationToken), cancellationToken);

    /// <summary>Cancels a code that nobody used yet.</summary>
    public Task<ApiOutcome<Unit>> CancelCodeAsync(Guid codeId, CancellationToken cancellationToken) =>
        ApiOutcome.SendAsync<Unit>(
            () => http.DeleteAsync($"api/v1/devices/pairing-codes/{codeId:D}", cancellationToken), cancellationToken);

    /// <summary>Logs one of my phones out at once ("That was not me").</summary>
    public Task<ApiOutcome<Unit>> LogOutDeviceAsync(Guid deviceId, CancellationToken cancellationToken) =>
        ApiOutcome.SendAsync<Unit>(
            () => http.DeleteAsync($"api/v1/devices/{deviceId:D}", cancellationToken), cancellationToken);
}
