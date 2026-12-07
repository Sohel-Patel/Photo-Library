using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>"The login ended while the app is open": where does the app go?</summary>
public class LoginWatchTests
{
    [Theory]
    [InlineData("")]
    [InlineData("trash")]
    [InlineData("settings")]
    [InlineData("#viewer")]
    [InlineData("?x=1")]
    public void LoginThatEnds_SendsThePersonToLogin(string page)
    {
        Assert.True(LoginWatch.ShouldGoToLogin(page, loggedIn: false));
    }

    [Theory]
    [InlineData("login")]
    [InlineData("/login")]
    [InlineData("Login")]
    [InlineData("login?x=1")]
    [InlineData("connect")]
    [InlineData("connect#x")]
    public void LoggedOutOnTheLoginPage_StaysThere(string page)
    {
        // Moving the person to the page they are on would throw away what they are typing.
        Assert.False(LoginWatch.ShouldGoToLogin(page, loggedIn: false));
    }

    [Theory]
    [InlineData("")]
    [InlineData("trash")]
    [InlineData("login")]
    public void StillLoggedIn_NobodyIsMoved(string page)
    {
        Assert.False(LoginWatch.ShouldGoToLogin(page, loggedIn: true));
    }
}
