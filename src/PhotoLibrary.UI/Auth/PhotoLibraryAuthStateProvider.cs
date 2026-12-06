using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;

namespace PhotoLibrary.UI.Auth;

/// <summary>
/// Tells Blazor who is logged in, so pages can use <c>[Authorize]</c> and <c>&lt;AuthorizeView&gt;</c>.
/// It asks the server (<c>/auth/me</c>) once and keeps the answer until someone logs in or out.
/// </summary>
public sealed class PhotoLibraryAuthStateProvider : AuthenticationStateProvider, IDisposable
{
    /// <summary>The name of the "authentication type": any non-empty name means "logged in" to .NET.</summary>
    public const string AuthenticationType = "PhotoLibrary";

    private static readonly AuthenticationState LoggedOut = new(new ClaimsPrincipal(new ClaimsIdentity()));

    private readonly AuthSession _session;
    private readonly ApiClient _api;
    private Task<(AuthenticationState State, bool CanKeep)>? _current;

    public PhotoLibraryAuthStateProvider(AuthSession session, ApiClient api)
    {
        _session = session;
        _api = api;
        _session.LoginStateChanged += OnLoginStateChanged;
    }

    public override async Task<AuthenticationState> GetAuthenticationStateAsync()
    {
        var loading = _current ??= LoadAsync();
        var (state, canKeep) = await loading;
        if (!canKeep && ReferenceEquals(_current, loading))
        {
            _current = null; // the server could not be reached: ask again next time
        }

        return state;
    }

    private async Task<(AuthenticationState State, bool CanKeep)> LoadAsync()
    {
        if (!await _session.IsLoggedInAsync(CancellationToken.None))
        {
            return (LoggedOut, true);
        }

        try
        {
            var user = await _api.GetCurrentUserAsync(CancellationToken.None);
            if (user is null)
            {
                return (LoggedOut, true);
            }

            var identity = new ClaimsIdentity(
                [
                    new Claim(ClaimTypes.NameIdentifier, user.UserId.ToString()),
                    new Claim(ClaimTypes.Name, user.UserName),
                    new Claim(ClaimTypes.Role, user.Role),
                ],
                AuthenticationType);
            return (new AuthenticationState(new ClaimsPrincipal(identity)), true);
        }
        catch (HttpRequestException)
        {
            return (LoggedOut, false);
        }
    }

    private void OnLoginStateChanged()
    {
        _current = null;
        NotifyAuthenticationStateChanged(GetAuthenticationStateAsync());
    }

    public void Dispose() => _session.LoginStateChanged -= OnLoginStateChanged;
}
