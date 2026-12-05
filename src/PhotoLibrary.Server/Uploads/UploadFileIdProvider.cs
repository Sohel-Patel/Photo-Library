using tusdotnet.Interfaces;

namespace PhotoLibrary.Server.Uploads;

/// <summary>
/// Tells tusdotnet how to make and check upload ids. A new provider is made for every request,
/// so it knows the logged-in user.
/// </summary>
/// <param name="ownerId">The logged-in user, or null if there is none.</param>
internal sealed class UploadFileIdProvider(Guid? ownerId) : ITusFileIdProvider
{
    public Task<string> CreateId(string metadata) =>
        ownerId is { } owner
            ? Task.FromResult(UploadFileId.Create(owner))
            : throw new InvalidOperationException("An upload can only be created by a logged-in user.");

    /// <summary>Only checks the form of the id. The owner check is in <see cref="UploadSetup"/> (OnAuthorize).</summary>
    public Task<bool> ValidateId(string fileId) => Task.FromResult(UploadFileId.IsValid(fileId));
}
