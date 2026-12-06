namespace PhotoLibrary.Contracts.Admin;

/// <summary>Answer of <c>GET /api/v1/admin/phone-addresses</c> (admin only): where a phone on the home network opens the server.</summary>
/// <param name="Addresses">
/// Web addresses to open on the phone, for example "http://192.168.1.20:5080". Empty when the server can only be opened on
/// this computer: <paramref name="ListenOnNetwork"/> is false, or no home network was found.
/// </param>
/// <param name="ListenOnNetwork">False: the setting <c>ListenOnNetwork</c> keeps the server reachable from this computer only.</param>
/// <param name="Port">The port the server listens on.</param>
public sealed record PhoneAddressesResponse(IReadOnlyList<string> Addresses, bool ListenOnNetwork, int Port);
