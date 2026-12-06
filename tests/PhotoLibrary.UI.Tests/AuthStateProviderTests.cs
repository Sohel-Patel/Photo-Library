using System.Security.Claims;
using PhotoLibrary.UI.Auth;

namespace PhotoLibrary.UI.Tests;

/// <summary>What Blazor pages learn about the logged-in person (for [Authorize] and the user name in the top bar).</summary>
public sealed class AuthStateProviderTests : IDisposable
{
    private readonly TestApp _app = new();
    private readonly PhotoLibraryAuthStateProvider _provider;

    public AuthStateProviderTests() => _provider = new PhotoLibraryAuthStateProvider(_app.Session, new ApiClient(_app.Api));

    public void Dispose()
    {
        _provider.Dispose();
        _app.Dispose();
    }

    [Fact]
    public async Task NobodyLoggedIn_IsAnAnonymousVisitor()
    {
        var state = await _provider.GetAuthenticationStateAsync();

        Assert.False(state.User.Identity?.IsAuthenticated);
    }

    [Fact]
    public async Task AfterLogin_PagesSeeTheUserNameAndRole()
    {
        await _app.LoginAsync();

        var state = await _provider.GetAuthenticationStateAsync();

        Assert.True(state.User.Identity?.IsAuthenticated);
        Assert.Equal(FakeServer.UserName, state.User.Identity?.Name);
        Assert.True(state.User.IsInRole("Admin"));
    }

    [Fact]
    public async Task Logout_TellsThePages_AndTheyGetAnAnonymousVisitor()
    {
        await _app.LoginAsync();
        await _provider.GetAuthenticationStateAsync();
        Task<Microsoft.AspNetCore.Components.Authorization.AuthenticationState>? announced = null;
        _provider.AuthenticationStateChanged += task => announced = task;

        await _app.Session.LogoutAsync(CancellationToken.None);

        Assert.NotNull(announced);
        Assert.False((await announced).User.Identity?.IsAuthenticated);
    }

    [Fact]
    public async Task PageReloadWhileServerIsDown_IsAnAnonymousVisitor_AndAsksAgainLater()
    {
        await _app.LoginAsync();
        _app.Server.IsDown = true;
        using var reloadedPage = new PhotoLibraryAuthStateProvider(_app.Session, new ApiClient(_app.Api)); // tokens saved, user not known yet
        Assert.False((await reloadedPage.GetAuthenticationStateAsync()).User.Identity?.IsAuthenticated);

        _app.Server.IsDown = false;

        var state = await reloadedPage.GetAuthenticationStateAsync();
        Assert.Equal(FakeServer.UserName, state.User.FindFirst(ClaimTypes.Name)?.Value);
    }
}
