using PhotoLibrary.Contracts.Auth;

namespace PhotoLibrary.Contracts.Devices;

/// <summary>Answer of <c>POST /api/v1/devices/pair</c>: the phone is logged in, like after a normal login.</summary>
/// <param name="Tokens">The token pair of the new device.</param>
/// <param name="UserName">Who the phone is logged in as (the person who made the code).</param>
public sealed record PairResponse(TokenResponse Tokens, string UserName);
