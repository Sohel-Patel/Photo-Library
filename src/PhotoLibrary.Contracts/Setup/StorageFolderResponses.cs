namespace PhotoLibrary.Contracts.Setup;

/// <summary>One message about a folder.</summary>
/// <param name="Code">For example "SystemDrive", "NetworkDrive", "NotEmpty", "ExistingLibrary", "NotFullPath".</param>
/// <param name="Severity">"Info", "Warning" (must be confirmed) or "Error" (the folder cannot be used).</param>
/// <param name="Message">Plain English, ready to show.</param>
public sealed record FolderIssueResponse(string Code, string Severity, string Message);

/// <summary>Answer of <c>POST /api/v1/setup/check-folder</c> (and of a successful <c>POST /api/v1/setup/storage</c>).</summary>
/// <param name="Path">The folder as the server will use it (full path, cleaned).</param>
/// <param name="CanUse">No errors.</param>
/// <param name="NeedsConfirmation">There are warnings: the person must tick "Use this folder anyway".</param>
/// <param name="IsExistingLibrary">A library is already there: its accounts are used, setup ends after the restart.</param>
/// <param name="FreeBytes">Free space on the folder's drive, or null if unknown.</param>
/// <param name="TotalBytes">Size of the folder's drive, or null if unknown.</param>
/// <param name="DriveKind">"Fixed", "Removable", "Network", "Other", or null if the drive is unknown.</param>
/// <param name="SuggestedPath">A better folder, for example "D:\PhotoLibrary" when "D:\" was chosen.</param>
public sealed record FolderCheckResponse(
    string Path,
    bool CanUse,
    bool NeedsConfirmation,
    bool IsExistingLibrary,
    long? FreeBytes,
    long? TotalBytes,
    string? DriveKind,
    bool IsSystemDrive,
    string? SuggestedPath,
    IReadOnlyList<FolderIssueResponse> Issues);

/// <summary>One drive in <c>GET /api/v1/setup/drives</c>.</summary>
/// <param name="Kind">"Fixed", "Removable" or "Network".</param>
/// <param name="SuggestedFolder">For example "D:\PhotoLibrary".</param>
/// <param name="IsRecommended">The drive the wizard picks first.</param>
public sealed record DriveResponse(
    string RootPath,
    string Kind,
    long TotalBytes,
    long FreeBytes,
    bool IsSystemDrive,
    string SuggestedFolder,
    bool IsRecommended);

/// <summary>Answer of <c>GET /api/v1/setup/drives</c>.</summary>
public sealed record DrivesResponse(IReadOnlyList<DriveResponse> Drives);

/// <summary>
/// Answer of <c>GET /api/v1/setup/state</c>: what the wizard needs to know before it starts.
/// Only answered before setup is done (409 afterwards).
/// </summary>
/// <param name="StorageRoot">The storage folder, or null when the wizard must choose it (setup mode).</param>
/// <param name="Storage">Free space and messages for <paramref name="StorageRoot"/>, or null in setup mode.</param>
/// <param name="FixedMaxStorageGb">A storage limit set in the config file: the wizard shows it and cannot change it.</param>
/// <param name="MinPasswordLength">The shortest password the server accepts.</param>
/// <param name="SuggestedServerName">The computer's name, as a first idea for the server name.</param>
public sealed record SetupStateResponse(
    string? StorageRoot,
    FolderCheckResponse? Storage,
    int? FixedMaxStorageGb,
    int MinPasswordLength,
    string SuggestedServerName);
