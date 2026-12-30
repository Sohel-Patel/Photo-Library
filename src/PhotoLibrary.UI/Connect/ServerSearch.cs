namespace PhotoLibrary.UI.Connect;

/// <summary>What <see cref="ServerSearch.FindAsync"/> found: the server (and its answer), or the problem in words.</summary>
internal sealed record ServerSearchResult(ConnectResult? Found, string? Problem);

/// <summary>
/// "Which of the addresses in this QR code is the server of the code?" (shared by <see cref="PhonePairing"/> and
/// <see cref="PhoneInvite"/>). Walks the addresses in order: the home-network rule first (plain http only to the home network, and
/// nothing is sent to a refused address), then <c>server/info</c> (no token, no code, 3 s). The first server that says it has the
/// code's id is the one. Nothing secret leaves the phone here.
/// </summary>
internal static class ServerSearch
{
    public static async Task<ServerSearchResult> FindAsync(
        HomeNetwork home, ServerConnector connector, IReadOnlyList<Uri> addresses, Guid serverId, string notACodeText, CancellationToken cancellationToken)
    {
        var sawOtherServer = false;
        string? otherProblem = null; // answered, but not a usable PhotoLibrary server
        string? cannotReach = null;
        string? notAllowed = null; // the home-network rule

        foreach (var address in addresses)
        {
            switch (await home.CheckAsync(address, cancellationToken))
            {
                case HomeNetworkAnswer.NotHomeNetwork:
                    notAllowed ??= HomeNetwork.PlainHttpMessage;
                    continue; // nothing is sent to this address, not even the question
                case HomeNetworkAnswer.CannotFindName:
                    cannotReach ??= ConnectTexts.CannotReach(address);
                    continue;
            }

            var probe = await connector.ProbeAsync(address, cancellationToken, ServerTrust.QuestionTimeout);
            if (probe.Succeeded)
            {
                if (probe.Info!.ServerId == serverId)
                {
                    // The server also has an encrypted port (task 5.4c): the code must go there. A server that this phone used encrypted before is
                    // never used without it, whatever address the code names.
                    var encrypted = await connector.EncryptAsync(probe, cancellationToken);
                    return encrypted.Succeeded ? new ServerSearchResult(encrypted, null) : new ServerSearchResult(null, encrypted.Message);
                }

                sawOtherServer = true;
            }
            else if (probe.Problem == ConnectProblem.CannotReach)
            {
                cannotReach ??= probe.Message;
            }
            else if (probe.Problem == ConnectProblem.PlainHttpOnInternet)
            {
                notAllowed ??= probe.Message;
            }
            else
            {
                otherProblem ??= probe.Message;
            }
        }

        var problem = sawOtherServer ? PairingTexts.OtherServer : otherProblem ?? cannotReach ?? notAllowed ?? notACodeText;
        return new ServerSearchResult(null, problem);
    }
}
