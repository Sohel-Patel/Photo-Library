using System.Net.Http.Json;
using PhotoLibrary.Contracts.Admin;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Contracts.Setup;

namespace PhotoLibrary.UI.Setup;

/// <summary>
/// The API calls of the setup wizard. Every call gives an <see cref="ApiOutcome"/>: a call that cannot reach
/// the server does not throw, so the wizard can show a message at the right place.
/// </summary>
public sealed class SetupClient(HttpClient http)
{
    /// <summary>The storage folder (or none yet), the password rule and the other facts the wizard needs. 409 when setup is done.</summary>
    public Task<ApiOutcome<SetupStateResponse>> GetStateAsync(CancellationToken cancellationToken) =>
        SendAsync<SetupStateResponse>(() => http.GetAsync("api/v1/setup/state", cancellationToken), cancellationToken);

    /// <summary>The drives of the computer (setup mode only).</summary>
    public Task<ApiOutcome<DrivesResponse>> GetDrivesAsync(CancellationToken cancellationToken) =>
        SendAsync<DrivesResponse>(() => http.GetAsync("api/v1/setup/drives", cancellationToken), cancellationToken);

    /// <summary>Checks a folder. The server writes nothing.</summary>
    public Task<ApiOutcome<FolderCheckResponse>> CheckFolderAsync(string path, CancellationToken cancellationToken) =>
        SendAsync<FolderCheckResponse>(
            () => http.PostAsJsonAsync("api/v1/setup/check-folder", new FolderCheckRequest { Path = path }, cancellationToken),
            cancellationToken);

    /// <summary>Uses the folder as storage. On success the server restarts a moment later (202).</summary>
    public Task<ApiOutcome<FolderCheckResponse>> ChooseStorageAsync(string path, bool confirmWarnings, CancellationToken cancellationToken) =>
        SendAsync<FolderCheckResponse>(
            () => http.PostAsJsonAsync(
                "api/v1/setup/storage", new ChooseStorageRequest { Path = path, ConfirmWarnings = confirmWarnings }, cancellationToken),
            cancellationToken);

    /// <summary>Creates the admin account and saves the server name and storage limit (201).</summary>
    public Task<ApiOutcome<Unit>> CreateAdminAsync(SetupRequest request, CancellationToken cancellationToken) =>
        SendAsync<Unit>(() => http.PostAsJsonAsync("api/v1/setup", request, cancellationToken), cancellationToken);

    /// <summary>Where a phone opens the server. Needs a login as admin.</summary>
    public Task<ApiOutcome<PhoneAddressesResponse>> GetPhoneAddressesAsync(CancellationToken cancellationToken) =>
        SendAsync<PhoneAddressesResponse>(() => http.GetAsync("api/v1/admin/phone-addresses", cancellationToken), cancellationToken);

    private static async Task<ApiOutcome<T>> SendAsync<T>(Func<Task<HttpResponseMessage>> send, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await send();
            return await ApiOutcome.FromAsync<T>(response, cancellationToken);
        }
        catch (HttpRequestException)
        {
            return ApiOutcome.Unreachable<T>(Auth.AuthSession.CannotReachServer);
        }
    }
}
