using PhotoLibrary.Contracts.Server;

namespace PhotoLibrary.UI.Connect;

/// <summary>What <see cref="ServerSearch.FindAsync"/> found: the server (and its answer), or the problem in words.</summary>
internal sealed record ServerSearchResult(ConnectResult? Found, string? Problem);

/// <summary>
/// "Which of the addresses in this QR code is the server of the code?" (shared by <see cref="PhonePairing"/> and
/// <see cref="PhoneInvite"/>). Walks the addresses in order: the home-network rule first (plain http only to the home network, and
/// nothing is sent to a refused address), then <c>server/info</c> (no token, no code, 3 s). The first server that says it has the
/// code's id is the one. Nothing secret leaves the phone here.
/// <para>
/// A code with the server's key (task 5.4e): every home address is asked over the encrypted port, and only a server with this key is the one. There is
/// no way back to plain http: somebody who blocks the encrypted port must not get the code.
/// </para>
/// </summary>
internal static class ServerSearch
{
    public static async Task<ServerSearchResult> FindAsync(
        HomeNetwork home, ServerConnector connector, IReadOnlyList<Uri> addresses, Guid serverId, KeyInLink? key, string notACodeText,
        CancellationToken cancellationToken)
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

            if (key is not null)
            {
                var isHttp = address.Scheme == Uri.UriSchemeHttp;
                var byKey = await connector.FindByKeyAsync(
                    isHttp ? ServerConnector.EncryptedAddress(address, key.Port)! : address, key.Fingerprint, cancellationToken);
                if (byKey.Succeeded && byKey.Info!.ServerId == serverId)
                {
                    return new ServerSearchResult(byKey, null);
                }

                if (byKey.Succeeded)
                {
                    sawOtherServer = true;
                    continue;
                }

                if (isHttp)
                {
                    if (byKey.Problem == ConnectProblem.CannotReach)
                    {
                        cannotReach ??= byKey.Message;
                    }
                    else
                    {
                        otherProblem ??= byKey.Message;
                    }

                    continue;
                }

                // An https address of the admin's own choice (an internet name): below, with a certificate that Android itself trusts.
            }

            var probe = await connector.ProbeAsync(address, cancellationToken, ServerTrust.QuestionTimeout);
            if (probe.Succeeded)
            {
                if (probe.Info!.ServerId == serverId)
                {
                    // The server also has an encrypted port (task 5.4c): the code must go there. A server that this phone used encrypted before is
                    // never used without it, whatever address the code names.
                    var encrypted = await connector.EncryptAsync(probe, cancellationToken);
                    if (encrypted.Succeeded)
                    {
                        return new ServerSearchResult(encrypted, null);
                    }

                    if (key is null && encrypted.Problem != ConnectProblem.NoEncryption)
                    {
                        return new ServerSearchResult(null, encrypted.Message);
                    }

                    otherProblem ??= encrypted.Message; // another address may still answer encrypted
                    continue;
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
