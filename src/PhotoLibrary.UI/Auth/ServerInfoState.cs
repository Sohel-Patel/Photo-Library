using PhotoLibrary.Contracts.Server;

namespace PhotoLibrary.UI.Auth;

/// <summary>
/// What the server said about itself last time (server/info): its name, and whether setup is done.
/// One place that the start gate, the setup wizard and the pages share. When the wizard finishes setup, it
/// calls <see cref="RefreshAsync"/>: the start gate then sees "setup done" and lets the person into the app.
/// </summary>
public sealed class ServerInfoState(ApiClient api)
{
    /// <summary>The last answer, or null if the server was never reached.</summary>
    public ServerInfoResponse? Info { get; private set; }

    /// <summary>The name the owner gave the server in the wizard, or null if there is none (yet).</summary>
    public string? ServerName => Info?.ServerName;

    /// <summary>Raised after every successful <see cref="RefreshAsync"/>.</summary>
    public event Action? Changed;

    /// <summary>Asks the server again.</summary>
    /// <exception cref="HttpRequestException">The server cannot be reached. The old answer is kept.</exception>
    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        Info = await api.GetServerInfoAsync(cancellationToken);
        Changed?.Invoke();
    }
}
