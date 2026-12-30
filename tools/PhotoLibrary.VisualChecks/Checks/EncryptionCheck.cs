namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Check 5.4: everything between the phone app and the server is encrypted (task 5.4). Part A, the move of an updated family phone, runs on the emulator;
/// its steps are in <c>PhoneBackupAccessCheck.Encryption.cs</c>, because they need the phone, the test pictures and the clean-up of check 3.8.
/// </summary>
public sealed class EncryptionCheck : IVisualCheck
{
    public string Name => "5.4";

    public string Description => "HTTPS at home, Part A (--device emulator-5554): the real apps 0.4.1 and 0.5.0 keep working with the new server; the new app over them moves to HTTPS by itself, without a login and without sending anything twice; after that nothing goes over plain HTTP; a copied library, a missing key file, a new address and a fake server";

    public bool NeedsLogin => false;

    public Task RunAsync(CheckRun run, DevApi? api, CancellationToken cancellationToken) => PhoneBackupAccessCheck.RunEncryptionAsync(run, cancellationToken);
}
