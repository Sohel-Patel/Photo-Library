namespace PhotoLibrary.Server.Uploads;

/// <summary>
/// A token that is cancelled when the server starts to shut down (for example when Windows stops
/// the service because the laptop is switched off). It is its own small type so tests can pretend
/// that the server is shutting down.
/// </summary>
public sealed record ServerStopping(CancellationToken Token);
