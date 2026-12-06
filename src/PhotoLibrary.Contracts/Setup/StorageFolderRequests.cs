using System.ComponentModel.DataAnnotations;

namespace PhotoLibrary.Contracts.Setup;

/// <summary>Body of <c>POST /api/v1/setup/check-folder</c>: a folder to check. The server writes nothing.</summary>
public sealed class FolderCheckRequest
{
    /// <summary>The folder as the person typed it, for example "D:\PhotoLibrary".</summary>
    [Required, MaxLength(1000)]
    public string Path { get; init; } = "";
}

/// <summary>Body of <c>POST /api/v1/setup/storage</c>: use this folder as the storage root.</summary>
public sealed class ChooseStorageRequest
{
    [Required, MaxLength(1000)]
    public string Path { get; init; } = "";

    /// <summary>The person ticked "Use this folder anyway". Needed when the check gave warnings.</summary>
    public bool ConfirmWarnings { get; init; }
}
