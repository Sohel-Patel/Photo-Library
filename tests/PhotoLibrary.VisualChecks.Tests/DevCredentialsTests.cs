using PhotoLibrary.VisualChecks;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>Reading the dev login from PL_DEV_USER and PL_DEV_PASSWORD, without ever showing it.</summary>
public sealed class DevCredentialsTests
{
    private const string SecretPassword = "very-secret-password-123";

    private static Func<string, string?> Variables(string? user, string? password) => name => name switch
    {
        DevCredentials.UserVariable => user,
        DevCredentials.PasswordVariable => password,
        _ => null,
    };

    [Fact]
    public void BothVariablesSet_LoginIsRead()
    {
        var ok = DevCredentials.TryRead(Variables("devadmin", SecretPassword), out var credentials, out _);

        Assert.True(ok);
        Assert.Equal("devadmin", credentials!.UserName);
        Assert.Equal(SecretPassword, credentials.Password);
    }

    [Fact]
    public void MissingPassword_ErrorNamesTheVariable_ButShowsNoValue()
    {
        var ok = DevCredentials.TryRead(Variables("devadmin", null), out _, out var error);

        Assert.False(ok);
        Assert.Contains(DevCredentials.PasswordVariable, error);
        Assert.DoesNotContain("devadmin", error);
    }

    [Fact]
    public void BothMissing_ErrorNamesBothVariables()
    {
        var ok = DevCredentials.TryRead(Variables("", null), out _, out var error);

        Assert.False(ok);
        Assert.Contains(DevCredentials.UserVariable, error);
        Assert.Contains(DevCredentials.PasswordVariable, error);
    }

    [Fact]
    public void PrintingTheLogin_ShowsNeitherUserNameNorPassword()
    {
        DevCredentials.TryRead(Variables("devadmin", SecretPassword), out var credentials, out _);

        var printed = $"{credentials}";

        Assert.DoesNotContain("devadmin", printed);
        Assert.DoesNotContain(SecretPassword, printed);
    }
}
