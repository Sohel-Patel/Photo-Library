namespace PhotoLibrary.Core.Configuration;

/// <summary>
/// The main server settings. They come from config (appsettings.json, the OS config file,
/// PHOTOLIBRARY_ environment variables, command line). Nothing here has a hard-coded default:
/// defaults live in appsettings.json.
/// </summary>
public sealed class PhotoLibraryOptions
{
    /// <summary>Prefix for environment variables, e.g. PHOTOLIBRARY_StorageRoot (used by Docker).</summary>
    public const string EnvironmentPrefix = "PHOTOLIBRARY_";

    /// <summary>Absolute path of the folder that holds photos, thumbnails, database and logs.</summary>
    public string StorageRoot { get; set; } = "";

    /// <summary>
    /// The id of the library that <see cref="StorageRoot"/> must hold: 32 hex characters, the same as in the folder's
    /// marker file (<c>photolibrary-library.json</c>, task 4.2). The setup wizard writes it. Empty: not known yet (a config
    /// from before task 4.2, or no library chosen yet).
    /// </summary>
    public string LibraryId { get; set; } = "";

    /// <summary>
    /// The second port, for encrypted connections (task 5.4). 0 turns them off. appsettings.json says 5443; the dev server and the
    /// check servers use 0 or their own free port, so that they never take the port of a real server on the same PC.
    /// </summary>
    public int HttpsPort { get; set; }

    /// <summary>HTTP port the server listens on.</summary>
    public int Port { get; set; }

    /// <summary>
    /// True: the server listens on the home network, so phones can open it (the setting in appsettings.json).
    /// False: only this computer can open it (http://localhost:Port).
    /// </summary>
    public bool ListenOnNetwork { get; set; }

    /// <summary>
    /// True (the setting in appsettings.json): the server announces itself on home networks that Windows calls Private, so a phone finds it
    /// again after its address changed (task 4.9). It does nothing when <see cref="ListenOnNetwork"/> is false.
    /// False for the dev server, the tests and the check servers: copies of one library have the same server id.
    /// </summary>
    public bool AnnounceOnNetwork { get; set; }

    /// <summary>
    /// What the server does after the setup wizard chose the storage folder.
    /// True (the setting in appsettings.json): it restarts itself inside the same process, in a few seconds.
    /// False: the process ends, and whoever started it (Windows Service, systemd, Docker) must start it again.
    /// Tests use false, so a test never starts a second, real server.
    /// </summary>
    public bool RestartInProcess { get; set; }

    /// <summary>
    /// The most seconds the server gets to stop cleanly (finish requests, stop background jobs). A Windows service
    /// must report "stopped" within the time the service manager allows (about 30 seconds), so keep this below that.
    /// </summary>
    public int ShutdownTimeoutSeconds { get; set; }

    /// <summary>
    /// While the server is in "library not found" mode (the library disk is missing, or the folder holds another
    /// library), it looks again after this many seconds and starts normally by itself when the right library is back.
    /// </summary>
    public int LibraryRecheckSeconds { get; set; }

    /// <summary>Total storage limit in GB. Null means no limit.</summary>
    public int? MaxStorageGb { get; set; }

    /// <summary>Uploads stop when free disk space drops below this many GB.</summary>
    public int MinFreeSpaceGb { get; set; }

    /// <summary>Most hashes a client may send in one <c>assets/check</c> request.</summary>
    public int MaxHashesPerCheck { get; set; }

    /// <summary>How many photos one page of <c>GET /api/v1/assets</c> has (the grid loads one page at a time).</summary>
    public int AssetPageSize { get; set; }

    /// <summary>
    /// Most items one request may move to the trash or bring back (<c>assets/trash</c> and <c>assets/restore</c>, task 5.1).
    /// </summary>
    public int MaxAssetsPerChange { get; set; }

    /// <summary>The largest file (photo or video) a client may upload, in MB.</summary>
    public int MaxUploadSizeMb { get; set; }

    /// <summary>
    /// An unfinished upload is deleted when nothing was sent for this many hours.
    /// Long on purpose: a home server is often switched off for days.
    /// </summary>
    public int UploadExpirationHours { get; set; }

    /// <summary>How often, in minutes, the server deletes expired unfinished uploads. It also does this at start.</summary>
    public int UploadCleanupIntervalMinutes { get; set; }

    /// <summary>The small thumbnail (for the grid) fits in a square of this many pixels.</summary>
    public int ThumbnailSmallPx { get; set; }

    /// <summary>The preview (for the full-screen viewer) fits in a square of this many pixels.</summary>
    public int ThumbnailPreviewPx { get; set; }

    /// <summary>WebP quality of the thumbnails, 1 (small file, ugly) to 100 (big file, best).</summary>
    public int ThumbnailQuality { get; set; }

    /// <summary>
    /// Most memory, in MB, the image library may use for pictures. A photo that needs more is
    /// worked on through temporary files in thumbs/tmp: slower, but the computer does not run out of memory.
    /// </summary>
    public int ThumbnailMemoryLimitMb { get; set; }

    /// <summary>How many photos get thumbnails at the same time. Use 1 on a small computer like a Raspberry Pi.</summary>
    public int ThumbnailWorkers { get; set; }

    /// <summary>How many waiting photos the thumbnail job takes from the database in one go.</summary>
    public int ThumbnailBatchSize { get; set; }

    /// <summary>
    /// How often, in minutes, the thumbnail job looks for waiting photos by itself. Normally a new upload
    /// wakes it at once; this is the safety net (for example, to try again after the disk was full).
    /// </summary>
    public int ThumbnailCheckIntervalMinutes { get; set; }

    /// <summary>
    /// An item in the trash is deleted forever (file, thumbnails and database row) this many days after it was
    /// moved there. Until then it can be restored, and it still counts towards the storage limits.
    /// </summary>
    public int TrashDays { get; set; }

    /// <summary>
    /// How often, in minutes, the server deletes forever the items that were in the trash for <see cref="TrashDays"/>.
    /// It also does this right after every start, so a server that was off for weeks catches up at once.
    /// </summary>
    public int TrashPurgeIntervalMinutes { get; set; }

    /// <summary>
    /// A running server copies its database to <c>backups/db</c> when this many hours passed since the last copy
    /// (every start makes a copy too, so this matters for a server that runs for days).
    /// </summary>
    public int DatabaseCopyIntervalHours { get; set; }

    /// <summary>How many of these daily database copies stay in the folder. The copies made at a start are counted separately.</summary>
    public int DatabaseDailyCopiesToKeep { get; set; }

    /// <summary>
    /// Where FFmpeg is: the folder that holds it, or the ffmpeg file itself. FFmpeg makes the pictures (posters)
    /// of videos. Empty: the server looks in the "ffmpeg" folder next to its own program, then on the PATH.
    /// If this is set but wrong, FFmpeg counts as "not found" (nothing else is searched) and videos get no
    /// posters. The server works without FFmpeg.
    /// </summary>
    public string FfmpegPath { get; set; } = "";

    /// <summary>
    /// The most seconds FFmpeg may take to read one picture of a video. When it needs longer, it is stopped and
    /// the video is marked as failed (so one bad file is not tried forever).
    /// </summary>
    public int VideoFrameTimeoutSeconds { get; set; }

    /// <summary>
    /// Addresses that go into the pairing QR code INSTEAD of the ones the server finds on its own network adapters
    /// (for example an https name, or a reserved address). Each one is "http://host:port" or "https://host", nothing more.
    /// Empty (the default): the server finds the addresses itself. Only the owner can write this (config file or command
    /// line), so an address here is allowed to be a loopback address (the phone check uses that through "adb reverse").
    /// </summary>
    public string[] PairingAddresses { get; set; } = [];
}
