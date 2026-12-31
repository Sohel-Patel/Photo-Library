# Self-Hosted Photo Library: Project Plan

## Pending on the new PC

Things that must be done on a PC without real family photos: the NEW PC (the second PC), or, since 2026-12-30, also the laptop (the old PC), whose installed server holds only test photos (rule in CLAUDE.md, "The laptop's server"). **When real family photos are on the laptop's server, never do them there again.**

On the laptop, checks 4.1 Part B and 4.9 Part B refuse next to the installation, unless the owner sets the one-run switch (task 5.4h, developer guide 7.3a: what to type, and how the installed server is put back).

- [ ] **Run the typed-reset hand tests from section 13 of `docs/tasks/4.10-forgot-admin-password.md`** on the NEW PC, or on the laptop while its server holds only test photos. (Added 2026-12-29; laptop allowed 2026-12-30. Check 4.1 Part B with B12r and B13r passed on the laptop on 2026-12-31.)

## Overview

A self-hosted photo backup and gallery, like a private Google Photos. It runs on any computer the owner chooses and keeps every photo on their own disk. The first install is my old Windows 11 laptop (a 300 GB partition, switched on only when needed), but nothing in the design depends on that setup.

**Goals for v1**

- Back up photos and videos from Android phones to a computer at home.
- Browse them on a timeline from the web and the phone, and download originals.
- Let anyone install it on Windows, Linux, Docker or a Raspberry Pi in under 10 minutes.
- Support several accounts on one server, for a family.

**Design principles that make it work on anyone's machine**

1. **Nothing hard-coded.** The storage folder, port, size limit and server name are chosen in a first-run setup wizard.
2. **One folder holds everything.** Photos, thumbnails, database and backups live under one storage root. Copy that folder and you have moved the server.
3. **Photos stay usable without the app.** Originals are kept untouched in plain year/month folders with their original names.
4. **No extra services.** The database is embedded SQLite, with no Postgres, Redis or other installs.
5. **Built for servers that are often off.** The phone queues backups, uploads resume after interruptions, and unfinished jobs restart on the next boot.
6. **Modest hardware.** The target is any 64-bit computer with 4 GB RAM, and a hard drive is fine.
7. **Private by default.** It works only on the home network unless the owner opts in. No telemetry, and nothing goes to any cloud.

**Not in v1:** face recognition, smart search, share links for people outside the home, an iOS app, photo editing.

## Architecture

Phone app and web browser -> ASP.NET Core server (REST API /api/v1, ingest pipeline, background jobs) -> storage root (library/, thumbs/, data/library.db).

The phone and the browser never touch files directly. Every read and write goes through the server's API, which keeps the storage folder and the database in step.

## Tech stack

| Part | Choice | Why |
| --- | --- | --- |
| Runtime | .NET 10 (LTS) | Supported until 14 Nov 2028 |
| Server | ASP.NET Core Web API on Kestrel | Cross-platform. Runs as a Windows Service, a systemd unit or in Docker, with no IIS |
| Database | SQLite via EF Core, WAL mode | One file inside the storage root, nothing to install |
| Web app | Blazor WebAssembly, served by the server | No separate web server, same C# models as the API |
| Shared UI | Razor Class Library | One set of gallery components for web and mobile |
| Mobile | .NET MAUI Blazor Hybrid, Android first | Reuses the shared UI, with native access to the photo gallery and background work |
| Images | Magick.NET | Thumbnails, HEIC/HEIF support, WebP output |
| Metadata | MetadataExtractor | Date taken, GPS, camera, orientation |
| Video | FFmpeg, started as a program. The Windows installer brings our own small build (task 4.8) | Poster frames (task 2.7). Without FFmpeg (Linux, developers) videos wait without a picture |
| Large uploads | tusdotnet (tus protocol) | Uploads resume after a Wi-Fi drop or shutdown |
| Login | ASP.NET Core Identity + JWT access and refresh tokens | Standard password hashing, per-device tokens for phones |
| Logs | Serilog, rolling files in the storage root | Users can attach a log file to a bug report |
| API docs | Built-in OpenAPI + Scalar UI | Test every endpoint before the apps exist |
| Build and test | `dotnet build` and `dotnet test` on my PC | Simple; no CI for now (GitHub Actions can be added later, optional) |

## Installation and packaging

| Platform | Package | Runs as | Notes |
| --- | --- | --- | --- |
| Windows 10/11 | Installer (.exe, Inno Setup) with a self-contained server | Windows Service, starts at boot without login | Adds a firewall rule for Private networks only |
| Linux x64 / ARM64 | Self-contained .tar.gz + install script | systemd service | ARM64 build covers Raspberry Pi 4/5 |
| Any OS with Docker | Docker image + docker-compose.yml | Container, restart unless stopped | Storage root mounted as a volume |
| macOS | Self-contained binary (later) | launchd | Low priority |

**First-run setup wizard** (built in Phase 2, task 2.3; details in "Phase 2, setup wizard" below): pick the storage folder (free space shown; warnings for the system drive, network drives and USB drives), create the admin account, optional storage limit, name the server, then show the address to open on the phone. The QR code comes with phone pairing in Phase 3.

**Connecting a phone:** scan the QR code (server address + one-time pairing code) or type the address. When the address changes, a logged-in phone finds the same server again with mDNS and a key proof (task 4.9).

**Updates:** GitHub Releases; opt-in update check; migrations run on start after an automatic database backup.

## Storage design

```text
<StorageRoot>/                  e.g. D:/PhotoLibrary or /srv/photos
├── photolibrary-library.json    library marker: { libraryId, createdUtc, format } (task 4.2; never changed)
├── library/<username>/<yyyy>/<MM>/   originals, never changed
├── thumbs/                      rebuilt automatically, safe to delete
│   ├── <ab>/                    <assetId>-small.webp, <assetId>-preview.webp (ab = first 2 characters of the id)
│   └── tmp/                     image library's temporary files for very big photos
├── uploads/tmp/                 resumable uploads in progress
├── data/library.db              SQLite database (WAL mode)
├── backups/db/                  library-*.db (at every start) and daily-*.db (once a day), last 7 of each
└── logs/
```

Config file: Windows `%ProgramData%/PhotoLibrary/config.json`, Linux `/etc/photolibrary/config.json`, Docker env vars. Another file can be given with the setting `ConfigFile` (`--ConfigFile <path>`) or the variable `PHOTOLIBRARY_CONFIG_FILE`; tests and visual checks always do this, so they never touch the real file. The setup wizard writes `StorageRoot` and `LibraryId` (the id in the folder's marker file, task 4.2a) into this file in one write (the only time the app writes its own config); every other key in the file is kept.

```json
{
  "StorageRoot": "D:/PhotoLibrary",
  "LibraryId": "0123456789abcdef0123456789abcdef",
  "Port": 5080,
  "MaxStorageGb": 290,
  "MinFreeSpaceGb": 5
}
```

**Rules**

- Files are filed by date taken (EXIF), falling back to the file's modified date.
- Originals are never changed; renamed only to avoid a name clash.
- Uploads stop when a user or server limit is reached, or free space drops below `MinFreeSpaceGb`.
- The database is copied to `backups/db/library-<date>.db` on every start, before the migrations run (SQLite online backup, newest 7 kept; built in task 4.6a).
- A running server also copies it once a day to `backups/db/daily-<date>.db` (settings `DatabaseCopyIntervalHours`, 24, and `DatabaseDailyCopiesToKeep`, 7; built 2026-12-27). The two kinds are counted separately, so many restarts never push out the daily copies. A failed daily copy is logged and tried again an hour later; the server goes on.
- The gallery reads only thumbnails, never originals.
- Thumbnails: `-small.webp` fits in `ThumbnailSmallPx` (400) for the grid, `-preview.webp` fits in `ThumbnailPreviewPx` (1920) for the viewer. Made upright (EXIF rotation), sRGB, without metadata. Thumbnail paths are built from the asset id only. A video gets the same two files from one frame of the video (task 2.7, only if FFmpeg is installed).
- One disk is not a backup. Phase 5 adds export to a second drive.

## Data model

```csharp
public class Asset
{
    public Guid Id { get; set; }
    public Guid OwnerId { get; set; }
    public string Sha256 { get; set; } = "";            // unique per owner: the duplicate check
    public string OriginalFileName { get; set; } = "";
    public string RelativePath { get; set; } = "";      // library/suhel/2026/12/IMG_....jpg
    public AssetType Type { get; set; }                 // Photo, Video
    public string MimeType { get; set; } = "";
    public long SizeBytes { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public double? DurationSeconds { get; set; }
    public DateTime TakenAtUtc { get; set; }
    public DateTime TakenAtLocal { get; set; }
    public DateSource TakenAtSource { get; set; }       // Exif, FileDate, UploadTime, FolderMonth (estimate)
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public string? CameraModel { get; set; }
    public ThumbStatus ThumbStatus { get; set; }        // Pending, Ready, Failed
    public string? ThumbError { get; set; }             // why thumbnails failed (max 500 chars)
    public int ThumbVersion { get; set; }               // +1 each time thumbnails are made; part of thumbnail links
    public bool IsFavorite { get; set; }
    public Guid? SourceDeviceId { get; set; }
    public DateTime UploadedAtUtc { get; set; }
    public DateTime? DeletedAtUtc { get; set; }         // in trash; deleted forever after TrashDays (30)
    public DateTime? PurgeRequestedAtUtc { get; set; }  // "delete forever has begun" note: written BEFORE any file is deleted (see docs/tasks/2.6-trash.md)
}
```

| Entity | Key fields | Purpose |
| --- | --- | --- |
| User (Identity) | UserName, Role (`Admin` or `User`), QuotaBytes, DisabledAtUtc (null = on), SignedOutAtUtc, CreatedAtUtc | Accounts and per-user limits. One admin (made by the setup wizard, no library); every other account is a member made from an invite (task 4.6a) |
| Device | Id, UserId, Name, LastSyncUtc (unused), LastSeenUtc, LastEncryptedUtc | Which phone uploaded what; `LastSeenUtc` is written at login, pairing, invite accept and refresh (the "last seen" of the users page); `LastEncryptedUtc` with it when that request was encrypted (task 5.4g) |
| Invite | Id, CodeHash (unique), CreatedByUserId, Label (up to 40 characters), CreatedAtUtc, ExpiresAtUtc, UsedAtUtc, CancelledAtUtc, UsedByUserId | An invite for a new member (task 4.6a, `Auth:InviteMinutes` default 60). Only the SHA-256 of the code is stored; no foreign keys on purpose |
| RefreshToken | TokenHash, DeviceId, ExpiresUtc, RevokedUtc | Phone sessions; revoke a lost phone |
| Album | Id, OwnerId, Name, CoverAssetId | Phase 5 |
| AlbumAsset | AlbumId, AssetId | Many-to-many |
| DeletedFingerprint | OwnerId, Sha256, DeletedAtUtc | The fingerprint of an item deleted forever (written in the same transaction that deletes its row, kept forever, removed only by "forget", by the startup check when the file is back in `library/`, or when the user is removed). No file name or other photo data. Key (OwnerId, Sha256). Task 3.6 |
| ServerSetting | Key, Value | Wizard choices: `ServerName`, and `MaxStorageGb` (only if a limit was chosen). A `MaxStorageGb` in the config file wins |

**Indexes:** unique (OwnerId, Sha256); (OwnerId, TakenAtUtc DESC); (DeletedAtUtc); (PurgeRequestedAtUtc); (RelativePath) for "does another row use this file?"; (OwnerId, DeletedAtUtc, TakenAtLocal) for the timeline months; (ThumbStatus, Type, UploadedAtUtc) for the thumbnail job, so it does not read the whole Assets table each time it wakes up.

## API and backup flow

| Method | Path | Purpose |
| --- | --- | --- |
| GET | `/api/v1/server/info` | No login. Name, version, `SetupDone`, `StorageReady` (false in setup mode), `ServerName` (null before setup), `ServerId` (random id made once at the first start with a storage folder, kept in the database; null in setup mode; the phone app saves it to know "same server, new address" from "another server"). The online check: the phone app asks this (no token) to see whether the server is on; free space is in `server/status` |
| GET | `/api/v1/server/status` | A member only (the admin gets 403, task 4.6d), normal mode only (task 3.4). What THIS user may upload now: `RoomBytes` (the smallest of: disk free minus `MinFreeSpaceGb`, server limit minus server used, user quota minus user used; trashed photos still count as used), `LimitedBy` (`Disk`, `ServerLimit` or `YourQuota`), `UploadsAccepted` + `Reason` (the words the upload check uses when it refuses), `UserUsedBytes`, `UserQuotaBytes`, `MaxUploadSizeBytes`, `MaxHashesPerCheck`, `AcceptedMimeTypes`. No paths, no other user's numbers, no server-wide total. The app shows the free space in Settings and (3.8) the Backup page uses it; the app's online / offline status itself comes from `server/info` (no login) |
| GET | `/api/v1/server/key` | A member only, normal mode only (task 4.9b). `PublicKey`: the public half of the server's key pair (ECDSA P-256, SubjectPublicKeyInfo as base64). The phone saves it, only over a connection it already trusts. 503 when the key file cannot be used |
| POST | `/api/v1/server/prove` | No login, normal mode only (task 4.9b). Body `{ random }` (32 bytes as base64; any other length is 400). 200 `{ signature, startNumber }`: the signature covers a fixed text, the random bytes, the `ServerId`, the address and port where the request ARRIVED (from the connection, never from a header) and a number made at each server start (`Contracts/Server/ServerProof.cs`). Limited per network address (`Auth:ProofAttemptsPerMinute`, default 20, 429 with Retry-After). 503 when the key file cannot be used |
| GET | `/api/v1/setup/state` | No login, before setup only (409 after). Storage folder + its free space and messages (null in setup mode), a limit fixed in the config file, minimum password length, suggested server name |
| GET | `/api/v1/setup/drives` | Setup mode only. Drives with free space and a suggested folder (409 once the folder is chosen) |
| POST | `/api/v1/setup/check-folder` | Setup mode only. Checks a folder (errors, warnings, existing library), writes nothing |
| POST | `/api/v1/setup/storage` | Setup mode only. Makes the storage folders, writes `StorageRoot` into the config file, answers 202, then the server restarts in normal mode |
| POST | `/api/v1/setup` | First run only (409 after). Admin account plus optional `ServerName` and `MaxStorageGb`; all or nothing |
| GET | `/api/v1/admin/phone-addresses` | Admin only. Addresses a phone on the home network can open (empty if `ListenOnNetwork` is false or there is no home network) |
| POST | `/api/v1/auth/login` | Access + refresh token. Limited per network address (`Auth:LoginAttemptsPerMinute`, default 20, 429 with Retry-After); the per-account lockout (401) is a separate rule. Task 4.6d: the body has `client` (`"web"` default, `"phone"`). A RIGHT password of the admin with `client: "phone"` gives 403 with `reason: "AdminNotOnPhone"` and makes no device and no token; a RIGHT password of an account that is turned off gives 403 `reason: "AccountDisabled"` (a wrong password stays the plain 401, so nobody learns which names exist) |
| POST | `/api/v1/auth/refresh` | New access token. Task 4.6d: an account that is turned off gets 401 with `reason: "AccountDisabled"`; any other refusal is the plain 401 |
| POST | `/api/v1/auth/logout` | Any logged-in account. Logs this device out (its refresh token stops working) |
| GET | `/api/v1/auth/me` | Any logged-in account (task 4.6d). `userId`, `userName`, `role`, `deviceId` and, for a member, `quotaBytes` (null = no limit) |
| POST | `/api/v1/auth/password` | Any logged-in account, the admin too (task 4.6d, answer Q6). Body `{ currentPassword, newPassword }`. 204; the account's OTHER devices are signed out (their refresh tokens end; their access tokens last at most `Auth:AccessTokenMinutes`), this one stays logged in. 400 with the field: `currentPassword` (not right: counts toward the wrong-password lockout) or `newPassword` (too short). Limited like login |
| POST | `/api/v1/devices/pair` | QR pairing code -> device tokens (not for the admin, and not for an account that is turned off, task 4.6d). Limited per network address (`Auth:PairAttemptsPerMinute`, default 10, 429 with Retry-After) |
| POST | `/api/v1/admin/invites` | Admin only (task 4.6b). Body `{ label? }` (JSON; `{}` is fine). Makes an invite that works once for `Auth:InviteMinutes` (default 60, 5 to 10,080); several can be open. 201 `{ id, inviteLink, addresses, expiresAtUtc }`; the link is `<address>/invite#v=1&id=<ServerId>&code=<22 chars>[&also=...]`; 409 when no address a phone could use exists. Only the SHA-256 of the code is stored |
| GET | `/api/v1/admin/invites` | Admin only. Open and recent invites (newest first; ones more than 30 days over are removed when a new one is made): label, times, `State` (`Waiting`, `Used` + the new user name, `Expired`, `Cancelled`). Never the code |
| DELETE | `/api/v1/admin/invites/{id}` | Admin only. Cancels an invite (204, also when it is already cancelled or over; unknown id 404; already used 409) |
| POST | `/api/v1/invites/peek` | No login. Body `{ code }`. 200 `{ serverName, expiresAtUtc, minPasswordLength }`, or 401 "This invite was already used." / "has expired." / "was cancelled." / "is not valid.". Changes nothing. Limited per network address (`Auth:InviteAttemptsPerMinute`, default 10, one counter with accept, 429 with Retry-After) |
| POST | `/api/v1/invites/accept` | No login. Body `{ code, userName, password, deviceName }`. In ONE transaction: the invite is used (one database command, one winner), a member (role `User`, never an admin) is made, then a device and tokens: 200 like `devices/pair`. A refused name or password gives 400 with the field and words (`userName`: 3 to 32 characters, letters a to z, digits, space . - _, not the admin's name, not taken, and no other account may have the same library folder) and the invite stays unused; 401 for the invite reasons; 429 |
| POST | `/api/v1/assets/check` | Hashes in (1 to `MaxHashesPerCheck`), two lists out: `Missing` (upload these) and `DeletedOnServer` (the user deleted these forever: a fingerprint and no row; do NOT upload, the server answers 409 at upload start). A photo in the trash is in neither list. Task 3.6 |
| POST | `/api/v1/assets/deleted/forget` | Body `{ "hashes": [...] }`, same rules as `check` (else 400). Removes only the logged-in user's fingerprints of items deleted forever, so the next backup uploads them again; 200 `{ "forgotten": n }` (a hash that is not remembered adds 0, not an error). The phone's "Back up again" button uses it (task 3.8). Task 3.6 |
| POST, PATCH, HEAD | `/api/v1/uploads` | Resumable upload (tus). A member only (the admin gets 403, task 4.6d) |
| GET | `/api/v1/timeline/buckets` | Photo count per month, and `MaxAssetsPerChange` (how many items one `assets/trash` or `assets/restore` may have; an older server sends no such field, then the app does not offer selecting many; task 5.1b). A member only (as every `assets`, `timeline`, `trash` and pairing-code endpoint: the admin has no library and gets 403, task 4.6d) |
| GET | `/api/v1/assets?month=2026-12&cursor=` | Page of photos for the grid |
| GET | `/api/v1/assets/{id}/thumbnail?size=small` | Thumbnail (`size=preview` for viewer) |
| GET | `/api/v1/assets/{id}/original` | Original, with Range support |
| GET | `/api/v1/files/{id}/{small\|preview\|original}?u=&v=&exp=&sig=` | Signed link, no token (for img and video tags) |
| DELETE | `/api/v1/assets/{id}` | Move to trash (204; already in the trash: 204, the date is kept; not yours: 404) |
| POST | `/api/v1/assets/{id}/restore` | Restore from trash (204; 409 if deleting forever has begun or the file is gone) |
| POST | `/api/v1/assets/trash` | Many to the trash in one step (task 5.1b). Body `{ "ids": [...] }`, 1 to `MaxAssetsPerChange` (default 1,000) different ids, else 400 and nothing changes. 200 `{ inTrash, notFound, trashDays }`; already in the trash: in `inTrash`, the date is kept; not yours looks the same as unknown |
| POST | `/api/v1/assets/restore` | Many back in one step (task 5.1b). Same body and rules. 200 `{ restored, notRestored: [{ id, reason }] }`, reason `NotFound`, `DeletingForever` or `FileMissing`; one bad item does not stop the others |
| GET | `/api/v1/trash?cursor=` | The trash, newest deleted first: `Items` (asset + `DeletedAtUtc` + `DaysLeft`), `NextCursor`, `TotalCount`, `TrashDays` |
| DELETE | `/api/v1/trash/{id}` | Delete forever (only an item that is in the trash, else 404): note first, then original, thumbnails, row (204) |
| POST | `/api/v1/trash/empty` | Delete forever everything in my trash (202 with the count; the files are finished in the background) |
| GET, POST | `/api/v1/albums` | Albums (Phase 5) |
| GET | `/api/v1/admin/library-report` | Admin only: counts per status, duplicates, DB vs disk, how many deleted-forever fingerprints are remembered, and (task 4.6d, C5) `PerUser`: user name, photos, videos, in trash, bytes, thumbnails pending / failed, fingerprints. NUMBERS ONLY: the old `Failed` list with file names and paths is gone (the reasons stay in the server log on the PC) |
| GET | `/api/v1/admin/overview` | Admin only (task 4.6e). Numbers for the users page: disk free, total used by all accounts, server limit, minimum free space, account count |
| GET | `/api/v1/admin/encryption` | Admin only (task 5.4). The logged-in phones that still need the update (no encrypted connection yet), and the `https://` addresses of the web page for other devices. |
| POST | `/api/v1/admin/new-key-warning/close` | Admin only (task 5.4g). Closes the warning "This server has a new security key" until the key changes again. 204 |
| GET | `/api/v1/admin/users` | Admin only. Every account (the admin first, with zeros): name, role, on / off, photos, videos, in trash, bytes used (trash counts), quota, last seen, phones, `canDelete` + `cannotDeleteReason`. Numbers only |
| PUT | `/api/v1/admin/users/{id}/quota` | Admin only. Body `{ quotaBytes }`, `null` = no limit. A limit below what is used is allowed (nothing is deleted). 204; admin or unknown id 404 |
| POST | `/api/v1/admin/users/{id}/disable` and `/enable` | Admin only. Turn a member off or on (`AccountStateService`; open tokens stop at once). 204 |
| POST | `/api/v1/admin/users/{id}/password` | Admin only. Body `{ newPassword }`. Same rules as other passwords (400 with the words), signs the member out of every phone. 204 |
| POST | `/api/v1/admin/users/{id}/sign-out` | Admin only. Signs a member out of all phones. 200 `{ phonesSignedOut }` |
| DELETE | `/api/v1/admin/users/{id}` | Admin only. Only a member with no photos, videos or trash items; otherwise 409 with the reason. Also removes its devices, refresh tokens, pairing codes, fingerprints and an empty library folder |

**Backup flow:** server/info -> find new photos -> SHA-256 each -> assets/check (batches of 500) -> tus upload of missing files -> server verifies hash, moves file into library, writes DB row, queues thumbnails -> phone calls assets/check again -> phone marks backed up. Backup is one-way.

**Confirming an upload:** the last tus PATCH does not report whether the server accepted the file. If the server rejects a finished upload (wrong hash, unsupported type, limit reached), it deletes the file and saves nothing. So after every upload the phone calls `assets/check` with that hash. It marks the photo as backed up only if the hash is no longer missing. If it is still missing, the phone tries again later.

## Security

- Identity password hashing, lockout after failed logins (per account). Login and pairing are also limited per network address (429 with Retry-After; the apps show "Too many tries. Wait a minute and try again.", never "wrong password").
- 15-minute access token + one refresh token per device, stored hashed; revoke from settings.
- **Access levels (task 4.6d).** Every endpoint under `/api/v1` has exactly one: nobody logged in, any logged-in account, a MEMBER only (`assets`, `timeline`, `trash`, uploads, `server/status`, pairing codes, "That was not me") or the ADMIN only (`admin/...`). The admin has NO library: every member endpoint answers 403 to it, also with a real token and a real asset id, and no admin answer holds a file name, path, asset id or signed link (counts and sizes only). `AccessPolicies` names the three levels; the test `EveryEndpoint_HasExactlyOneAccessLevel` (and a table of every endpoint in `AccessLevelTests`) fails when an endpoint has none, so a new one cannot be forgotten.
- **An account that is turned off or signed out is stopped on its NEXT request (task 4.6d).** An access token cannot be revoked, so `AccountGate` (a small in-memory table, loaded per account on first use and updated by `AccountStateService` in the same process) checks EVERY request that has a token: the account must exist and be on, the role in the token must still be the account's role, and the token's sign-out epoch must be the account's. The epoch (`ep` claim; 0 until the first sign-out, then the time of the latest "sign out of all phones" / reset / turn off) is also part of every signed file link's signature, so links made before a sign-out stop working and links made after it work (the expiry cannot tell them apart: all links of one time block are the same). The admin account cannot be turned off or signed out this way. At start the server only COUNTS what the admin owns (rows, fingerprints, unfinished uploads) and writes one warning line; it changes nothing.
- **Invites (tasks 4.6b, 4.6f, 4.6g).** New accounts are made only from an invite QR code (there is no sign-up). The code is 128 random bits, only its SHA-256 is stored, it works once, ends after `Auth:InviteMinutes` (default 60) and can be cancelled; ONE database command decides which phone wins; `invites/peek` and `invites/accept` are limited per network address (`Auth:InviteAttemptsPerMinute`, 429 with Retry-After); the code is never written to a log. An invite always makes a member, never an admin. A member's name is 3 to 32 characters (letters, digits, space, `.`, `-`, `_`), not the admin's name, and its library folder name must not belong to another account. The admin can log in on the web only, never on the phone (`AdminNotOnPhone`). The README tells families all of this (task 4.6h; `ReadmeTests` keep its numbers, button names and words equal to the code).
- **The server's key pair (task 4.9b).** `data/server-identity.key`, made once, proves to a phone that a server at a new address is the same server. The file is created with its final rights: only the account that runs the server (Windows: no inherited rights; Linux: 0600). They are checked at each start and put right, or one warning is logged. The private half is never in an answer or the log. A key file that is damaged or cannot be read is never replaced and never stops the server: the two endpoints then answer 503. File Explorer cannot copy this file when the installed service made it; the README's move guide (part 9) has the Administrator command for it.
- **The announcement on the home network (task 4.9c).** The server says with mDNS (UDP 5353) where it is, so a phone can find it at a new address. It says only the service type `_photolibrary._tcp`, the server id and the port, plus its IP address; never the PC's name, the server's name, a user or the version. Only in normal mode after the setup, only on networks that Windows calls **Private**, and it answers only askers in the same subnet, with limits against a flood. It says goodbye when it stops. Setting `AnnounceOnNetwork` (default true; false for the dev server, tests and checks). The installer's rule `PhotoLibrary discovery` allows UDP 5353 for our program, Private networks and local subnet only. An announcement proves nothing: the phone trusts only the proof of task 4.9b.
- **A forgotten admin password (task 4.10, release 0.4.1).** Two ways back in, never by e-mail: (1) the admin's **recovery code** (20 random
  letters and digits, only its SHA-256 is stored; shown once by the setup wizard and by "Make a new recovery code" after the current password;
  `auth/recover` judges the new password first, then gives ONE plain answer for every refusal, has its own per-address limit
  `Auth:RecoveryAttemptsPerMinute` and its own lockout of the account, so wrong codes never lock the login; a use sets the password, signs out every
  admin login and makes a new code; never logged); (2) the **reset on the server PC** (`PhotoLibrary.Server.exe reset-admin-password`, Start menu
  "Reset the admin password"): only an Administrator of that PC, no network part, password typed twice and hidden, one safety copy, one transaction
  that changes only the admin's row and refresh tokens, logged with the Windows user but never the password. Because another program can change
  the database now, `AccountGate` reads an account again after `Auth:AccountGateRefreshSeconds` (30). Members ask the admin (Users page).
- Every file request checks the owner.
- Server builds all paths; client file names never choose a folder.
- Upload size limit; type checked from content.
- HTTP on the home network; remote access via Tailscale or a reverse proxy with a real certificate. The setting
  `ListenOnNetwork` (default true) lets phones on the home network open the server; false = this computer only.
  Until setup is done, the setup endpoints need no login (nobody can log in yet), so anyone on the home network could
  finish the setup first. Accepted for a home server; do the setup soon after the first start, and the startup log in
  setup mode says which address to open.
  The startup log says which address to open on the phone. The Windows Firewall must allow the port on Private
  networks only (see docs/tasks/2.2f-phone-access.md).
- Android app (task 3.2): plain `http` only to the home network (10.x, 172.16-31.x, 192.168.x, link-local, this phone
  itself, private IPv6; NOT 100.64.0.0/10, which providers use for CGNAT). Android only knows "plain http: yes or no" for the
  whole app, so the app allows it and enforces the rule itself, in front of every request (`HomeNetworkOnlyHandler`);
  `https` works to any address. The app never sends a token to an address whose `ServerId` is not the one the person
  logged in to. Tokens are kept in the phone's secure storage (Android Keystore), the address and `ServerId` in
  Preferences; Android's cloud backup is off.
- Signing key generated on first run, never in the repository. No telemetry.
- Web app: both tokens are kept in the browser's localStorage (shared by all tabs, survives a reload). The app
  refreshes them when 20 % of the access token's life is left (timed with the server's `Date` header), inside a
  `navigator.locks` lock so two tabs never use the same one-time refresh token. Log out revokes the device's
  refresh token on the server and deletes the tokens in the browser.

## Solution structure

```text
PhotoLibrary/
├── src/
│   ├── PhotoLibrary.Server/      API, tus, serves web app, Windows Service / systemd
│   ├── PhotoLibrary.Core/        ingest, hashing, EXIF, thumbnails, paths, quotas
│   ├── PhotoLibrary.Data/        EF Core DbContext, entities, migrations
│   ├── PhotoLibrary.Contracts/   shared DTOs
│   ├── PhotoLibrary.UI/          Razor Class Library
│   ├── PhotoLibrary.Web/         Blazor WebAssembly
│   └── PhotoLibrary.Mobile/      .NET MAUI Blazor Hybrid (Android)
├── tests/
├── deploy/ (docker, windows, linux)
└── samples/
```

Rule: `Core` knows nothing about HTTP or the database provider.

## Roadmap

| Phase | Work | Gate |
| --- | --- | --- |
| 0 Foundations | Git repo, solution, config, storage root, logging | `dotnet build` and `dotnet test` pass on my PC |
| 1 Server MVP | Setup, login, upload + duplicate check, EXIF, thumbnails, timeline API, startup check (last task) | 1,000 test photos uploaded, no duplicates, all thumbnails ready |
| 2 Web app | Wizard, login, timeline grid, viewer, download, trash, video posters and swipe on videos (task 2.7) | Whole library scrolls smoothly in a browser. **Passed 2026-12-06** (see "Phase 2 gate result"). **Phase 2 done 2026-12-07:** task 2.7 (video posters, swipe on videos) passed its phone test |
| 3 Android app | QR pairing, Backup now, status ("Backup complete" only after assets/check), browse, download | Full phone backs up; shutdown mid-upload resumes. **Phase 3 done 2026-12-18** (gate 3.9c passed on the Oppo and on the emulators; one known cosmetic exception: R5 navigation pill on tablets in landscape, see Backlog) (see "Phase 3 plan") |
| 4A Family-ready on Windows | Windows service + installer (Private-only firewall rule), storage marker + a manual move guide, Content-Security-Policy header, README + Windows release steps (with a router DHCP reservation guide). Plan: "Phase 4A plan" below. The other Phase 4 ideas moved to the Backlog (2026-12-18) | Fresh Windows PC from the README alone in under 10 minutes; pair by QR; back up; PC restart brings the server back without a login; missing disk handled. **Phase 4A done 2026-12-20** (gate 4.5: automated part passed; the owner installed release 0.1.0 on a friend's Windows 11 laptop from the README: install, wizard, pairing, backup and web app worked; Smart App Control had to be turned off, now in the README; see `docs/tasks/4.5-phase-4a-gate.md`) |
| 4C Family accounts | The admin runs the server only and never sees any photos (no library, no phone login); an admin web page to manage users (list, quota, turn off / on, reset password, sign out of all phones, delete only when empty); new family accounts only from an invite QR code scanned in the phone app; the library report shows counts and sizes only; release 0.2.0 (ApplicationVersion 4). Plan: "Phase 4C plan" below. (There is no Phase 4B) | Fresh 0.2.0 install; two family members join by invite on two phones and back up; each sees only their own photos and the admin sees none; quota, sign-out, turn off / on and password reset work. **Plan approved 2026-12-20 (answers Q1 to Q11); current phase. 4.6a to 4.6h built (4.6h: README for families, docs); 4.6i release build and 4.6j gate are next** |
| 5 Extras | Albums, favourites, export, **HTTPS at home (task 5.4: plan approved 2026-12-30, being built, `docs/tasks/5.4-https-at-home.md`) and then automatic backup on the home Wi-Fi (task 5.3: plan approved 2026-12-30, not built, `docs/tasks/5.3-automatic-backup.md`), both together in the next version, 0.6.0, after one shared gate, `docs/tasks/5.x-shared-gate.md`**, selection mode (select several items in the timeline, then act on all of them: **task 5.1, done 2026-12-28, the owner's hand test passed, released in 0.4.0**, `docs/tasks/5.1-select-many-photos.md`; the trash is on the Backlog), choose what the phone backs up (**task 5.2: built, gate passed 2026-12-30, released as 0.5.0; the owner tested the files from GitHub on 2026-12-31: everything works. Marked as the final and latest release on 2026-12-31**, `docs/tasks/5.2-what-to-back-up.md`), tone-map HDR video posters (iPhone HLG videos look flat), real video fullscreen in the app (the WebView has no fullscreen for video: the button is hidden in the app; found in task 3.3b), swipe on to the next photo from the edge of a zoomed photo (left out of task 3.3f), choose which folders of the phone to back up (Phase 3 backs up all photos and videos; task 5.2 added "Camera only" or "Everything"; one by one folders stay a later idea), a real tablet layout (task 3.R only makes sure nothing is broken on a tablet), remote access via Tailscale with https (Tailscale certificates; then the Tailscale range 100.64.0.0/10 can be looked at again for the app's "home network" rule, see `docs/tasks/3.2-connect-and-login.md`), update the Google code scanner package when the MAUI workload allows the newer AndroidX versions (task 3.5d uses 116.1.0.12; the newest, 116.1.0.17, fails with NU1608) | - |
| 6 Smart (optional) | Search, face grouping (ONNX) | - |

### Phase 2 gate result

**Passed on 2026-12-06:** "the whole library scrolls smoothly in a browser on the home network".

- **Library used:** all of `C:\TestPhotos` in the dev library: 652 items (629 photos incl. 43 HEIC, 23 videos) in 32 months
  (2022-01 to 2026-12); the biggest month, July 2025, has about 145 items. 629 photos Ready, 0 Failed, 23 videos Pending
  (no posters yet: task 2.7), 0 duplicates, 0 rows without a file, 0 files without a row. The upload tool skipped 1 exact
  copy and 21 items that were already there.
- **Visual checks on that library** (all passed on the last run): 2.2 web shell; 2.4 photo grid, including the month with
  several pages (server with `--AssetPageSize 5`); 2.5 viewer over all 652 items, desktop and phone; 2.6 trash on
  temporary copies (`.devdata` unchanged). `dotnet test`: 954 tests pass.
- **Release timing** (check 2.4, step 7, limit: at least 55 frames/s and no frame over 100 ms): 59.1 to 59.6 frames/s on every
  run when it was clean (2 of 4 runs). The other two runs had one or two single slow frames (117 ms and 150 ms) with
  57 to 60 frames/s. The PC was busy then (Windows Defender scanning the 4.7 GB copy the check makes just before it
  measures); this is a guess, not proven. The limits were not loosened. If this check fails again on a quiet PC, look at it again.
- **Phone test on the home network (by the project owner):** scrolling the whole library (July 2025 too), swiping on
  photos, video playback, move to trash and restore: all worked.
- **Check changes found by the big library:** a month taller than the screen is loaded only as far as it is near the
  window (by design). Checks 2.4 and 2.6 expected every cell of such a month at once; they now scroll down through it (2.4)
  and compare the loaded cells with the start of the server's list (2.6). The app did not change.
- **Found in the phone test (not blockers):** videos show as grey boxes, and swiping does not work on a video. Both are task 2.7.

### Phase 1, last task: Startup check

Runs once each time the server starts, before it accepts uploads. It repairs what a sudden stop
(laptop switched off, power cut) can leave behind:

- **(a) Finish completed uploads left in `uploads/tmp`.** If the server shuts down while it saves a
  finished upload, the file is kept in `uploads/tmp`. The startup check saves it the normal way
  (check hash and type, read the date, move into `library/`, save the row), then removes it from `uploads/tmp`.
  The phone's device is not known at start, so these photos have no source device.
- **(b) Library files without a database row.** A sudden stop between "move into library" and
  "save row" leaves a file that no row points to. For each such file: compute its hash. If the
  owner already has that hash (trash included) and that photo's file exists, delete the file (it is a
  second copy). If that photo's file is missing, keep the copy and log a warning. Otherwise create the
  missing row (adopt it) where the file is, with ThumbStatus Pending. Without a date inside the file,
  the adopted photo keeps its folder's month: the file's modified date if it is in that month
  (`FileDate`), otherwise the 15th of the month, saved as `FolderMonth` so we know it is an estimate.
- Files the server did not make (not `library/<user>/<yyyy>/<MM>/<file>`, unknown user folder, not a
  photo or video) are left alone: logged at Debug level and counted in the summary.
- A file whose path has a row is never opened, changed or deleted. A problem with one file is logged
  and the check goes on with the next one; the server always starts.

**Speed:** the check blocks the start (simple, and nothing else touches the files meanwhile). It reads
only the paths of all rows (one query) and the file names in `library/` (one folder walk); only files
without a row are opened. It logs one summary line with its time, e.g. `Startup check finished in 0.4 s:
0 uploads saved, ...`. If this ever gets slow on a big library, move it to the background (it would
then need a lock with uploads).

### Phase 2, first task: Signed URLs

Signed URLs for thumbnails and originals (img tags cannot send a Bearer token): per-asset signature with expiry, for both the web and the phone app.

- **Links in the list:** every item of `GET /api/v1/assets` has `urls.small`, `urls.preview` (null unless
  ThumbStatus is Ready) and `urls.original`. Links are relative (`/api/v1/files/...`); the phone adds its server address.
- **Signature:** HMAC-SHA256 over `kind|assetId|ownerId|version|exp`. The key is derived (HKDF) from the
  existing signing key in `data/`; the client never sees it. A link works for one asset and one kind only
  (a thumbnail link cannot download the original).
- **Owner check:** the signature is checked first, then the asset must belong to the user in the link (`u`),
  as for every other file request. Bad or expired signature: 403. Unknown asset, other owner or no file: 404.
- **Expiry in time blocks:** the browser caches by the full URL, so `exp` is rounded:
  `exp = (floor(now / L) + 2) × L`. All links of one kind made in the same block are the same, and each works for
  L to 2L. L = `Auth:ThumbnailUrlHours` (168, 7 days) for small and preview, `Auth:OriginalUrlHours` (6) for originals.
- **Version:** thumbnail links carry `Asset.ThumbVersion`, so remade thumbnails get new links and the one-year
  cache never shows an old thumbnail.
- **Logs:** signatures are never written to the log.
- The Bearer endpoints `/assets/{id}/thumbnail` and `/original` stay (the phone can use them for downloads).

### Phase 2, admin pages: Rebuild all thumbnails

A "Rebuild all thumbnails" button sets every photo back to Pending, so the thumbnail job makes all
thumbnails again. Use it after changing the thumbnail settings (`ThumbnailSmallPx`, `ThumbnailPreviewPx`,
`ThumbnailQuality`). Each remade thumbnail gets a new `ThumbVersion`, so browsers fetch the new files.
Not part of task 2.1.

### Phase 2, setup wizard

Replaces the "Setup needed" page. Built in task 2.3 (notes in `docs/tasks/2.3-setup-wizard.md`).

- **Two server modes.** With no `StorageRoot` the server starts in **setup mode**: only the web app, `server/info` and
  the storage step of the wizard work; every other `/api` address answers 503 "Setup is not finished: choose a storage
  folder first". There is no database, login or background job, and the log goes to the console only. With a
  `StorageRoot` the server runs in **normal mode**. A relative `StorageRoot` is still an error that stops the start.
- **The storage folder is step 1**, because the admin account lives in the database inside that folder. When the
  folder is chosen, the server makes its folders, writes `StorageRoot` into the config file and **restarts itself
  inside the same process** (`Program.cs` runs build, run, restart in a loop). The page asks `server/info` every
  second (up to 60 s) until `StorageReady` is true. The setting `RestartInProcess` (default true) can be false: the
  process then ends, and a service manager (Windows Service, systemd, Docker) must start it again.
- If `StorageRoot` already comes from elsewhere (Docker variable, command line, an existing config), step 1 only shows
  the folder and its free space. If the config file does not decide `StorageRoot` (a variable or the command line wins),
  the wizard cannot change it and says where it is set. If the chosen folder already holds a library (`data/library.db`),
  its accounts are used and the wizard ends at the login page.
- **Folder warnings** (the person must tick "Use this folder anyway"): system drive, network drive (mapped), USB
  drive, top of a drive, folder not empty. **Errors** (cannot be used): not a full path, a `\\server\share` path
  (free space cannot be read there), drive missing or not ready, CD/DVD or memory disk, a file with that name, no
  permission, free space below `MinFreeSpaceGb`.
- **Steps:** 1 storage folder, 2 admin account, 3 storage limit (optional, 1 GB up to the disk size), 4 server name
  (1 to 50 characters, default the computer's name), 5 done. Steps 2 to 4 are sent together in one `POST /setup`, so
  nothing is half saved. The admin is logged in at once, and the last page shows the phone address.
- **Rules live in `SetupWizard`** (plain C# in `PhotoLibrary.UI`, tested without a browser); the pages only show its state.
- **Server name:** shown in the top bar and on the login page (the app name stays in the page title).
- Not in v1 of the wizard: changing or moving the storage folder afterwards, a QR code, changing the port or
  `ListenOnNetwork`. See "Risks" for what happens if the folder changes.

### Phase 2, task 2.7: Video improvements

Found in the phone test of the Phase 2 gate. "Video posters" moves here from Phase 5 (decided 2026-12-06). Two parts, built
in this order: **2.7a** swipe on videos (small), **2.7b** poster job on the server, **2.7c** posters in the grid, the trash
page and the viewer, **2.7d** visual check, docs, and a new phone test. One task, one commit each, as in 2.6. Detailed notes
are in `docs/tasks/2.7-video-improvements.md` (approved plan; it also says what happens when `FfmpegPath` is wrong).

**A. Video posters (FFmpeg stays optional)**

- **What:** one frame of the video, made as the same two WebP files as for photos: `<assetId>-small.webp` (grid) and
  `<assetId>-preview.webp` (poster in the viewer). Same folders, same signed links, same `ThumbVersion` rule. Nothing new in
  the API: `urls.small` and `urls.preview` of a video are filled when its ThumbStatus is Ready, as for a photo.
- **FFmpeg is found** in the setting `FfmpegPath` (optional: a folder or the file), otherwise on the PATH. The server looks
  once at start and writes one log line: "FFmpeg found: <version>" or "FFmpeg not found: video posters are skipped".
- **Without FFmpeg:** videos stay Pending and keep the grey cell with the play icon, exactly as today. The thumbnail job
  does not take them (so it still ends and never loops) and nothing is logged as an error. If FFmpeg is installed later,
  the next start of the server makes the posters of all waiting videos by itself.
- **A video FFmpeg cannot read** (broken file): ThumbStatus Failed with the reason, grey cell, the job goes on with the next.
- **Which frame:** at 1 second (the very first frame is often black). A video shorter than 1 second has no frame at 1 second,
  so its poster comes from the first frame (decided 2026-12-06). The same fallback is used if FFmpeg gives no picture at 1
  second (for example a video only a little longer than 1 second). The picture must be upright: phone videos carry a
  rotation flag, so test with a portrait video. Unit tests: a short video asks the frame maker for time 0, a longer one for 1 second.
- **How:** FFmpeg writes one frame into `thumbs/tmp`, then the existing `ThumbnailGenerator` makes the two WebP sizes (same
  quality, sRGB, no metadata), then the temporary frame is deleted. FFmpeg gets a time limit (about 30 s) and the
  cancellation token. It only reads the original; nothing is written inside `library/`. Skipped for videos in the trash.
- **Grid and Trash page:** a video with a poster is a picture cell like a photo, with a **small play icon on top** (a corner,
  so it hides little of the picture; the exact place is decided when building, from a screenshot). A video without a poster
  stays the grey cell with the play icon. The pictures load lazily like those of photos. `AssetCells.KindOf` gets a new kind.
- **Viewer:** the poster is the `poster` of the `<video>` (small one first, then the preview, as for photos). No poster: as today.
- **Not in 2.7:** a duration label on the cell, playing videos in the grid, changing which frame is used, "Rebuild all
  thumbnails" (it will include videos when it is built).
- **Installing FFmpeg on Windows (for the owner):** open PowerShell and run `winget install Gyan.FFmpeg`, then close it and open a
  NEW PowerShell (the PATH is read when it starts). `ffmpeg -version` must print a version. Then restart the server. The same
  download has `ffprobe`. Linux: `sudo apt install ffmpeg`. Docker: the image will install it. If the server runs as a Windows
  Service later, the service may not see your PATH: set `FfmpegPath` in the config file then.
- **Decided in task 4.8 (2026-12-26):** FFmpeg comes with the Windows installer (`docs/tasks/4.8-ffmpeg-in-the-installer.md`);
  nothing has to be installed by hand on Windows.

**B. Swipe on videos**

- **Today:** `viewer.js` ignores a finger that goes down on the `<video>`, because the browser's controls cover the whole
  video and dragging the seek bar sideways must not change the photo. The result: you cannot swipe away from a video.
- **Wanted (like Google Photos):** swipe works on the video picture. Only the control bar at the bottom of the video
  (play, seek bar, volume) belongs to the video. A finger that goes **down** in the bottom zone of the video is a control; a
  finger that goes down anywhere else on the video is a swipe (same rule as for photos: at least 50 px sideways and clearly more
  sideways than up or down). A swipe that starts on the picture and ends over the bar still counts as a swipe. A tap on the picture
  still plays and pauses (the browser does that).
- **The bar zone** is one constant in `viewer.js`, about 64 px from the bottom edge of the video (Chrome's bar is roughly
  48 to 56 px). Browsers differ and the bar hides itself while playing, so the owner must test the number on the real phone.
- **Unchanged:** keys on a computer (Left and Right on a focused video still jump in the video), the mouse (it does not
  swipe), the buttons, fullscreen (it has its own controls).
- **Tests:** the rule is in JavaScript, so visual check 2.5 (phone size, real touch swipes) gets new steps: a swipe on the
  picture of a video, also while it plays, goes to the next item; a swipe that starts in the bar zone does not change the item;
  photos still swipe as before. The check for 2.7c shows posters in the grid and in the viewer, and the grey cell when FFmpeg is
  not found (server started with `FfmpegPath` pointing at nothing). Unit tests (a fake frame maker, no FFmpeg needed): no FFmpeg
  means videos stay Pending and the job ends; a failing video becomes Failed with a reason; a good one gets both files, Ready and
  a new version; videos in the trash are skipped; the cell kinds in the grid. One real-FFmpeg test runs only when FFmpeg is installed.
- **Gate for 2.7:** the owner's phone test: a month full of videos shows pictures with a play icon, and swiping works on a video.

**Task 2.7 result (done 2026-12-07; the owner's phone test passed)**

- **Done:** 2.7a swipe on videos, 2.7b poster job (FFmpeg optional), 2.7c posters in the grid, Trash page and viewer, 2.7d visual check `2.7` and these docs. `dotnet test`: 1,011 tests pass.
- **Visual check 2.7** (one temporary copy of `.devdata`, two servers on it): without FFmpeg (`FfmpegPath` pointing at an empty folder) the log says so with the path, nothing is tried and every video stays a grey cell; with FFmpeg all 23 videos and 2 made-up clips get posters in about 15 s, the broken clip fails with a reason, a trashed video waits and gets its poster after Restore. Every poster is a 200 WebP, small enough and upright like `ffprobe` says (21 of the 24 are portrait). Grid, viewer (a poster before Play, a touch swipe on the phone) and Trash page work at desktop and phone size; `.devdata` was not changed. Checks 2.5 (109 steps) and 2.6 (161 steps) pass. Check 2.4 needed a third run: the first two each had ONE Release frame of 100.x ms in "fast jumps" (limit: at most 100 ms; not loosened), the third passed with 58.6 to 58.7 frames/s and 83 ms at most. Details: `docs/tasks/2.7-video-improvements.md`.
- **Phone test (by the project owner, 2026-12-07): passed.** A month full of videos shows pictures with a play badge; the poster shows before Play; swiping works on a paused and on a playing video; dragging the seek bar does not change the item (64 px bar zone is right on the owner's phone); trash and restore work.
- **HDR poster:** one video of the library is HDR (`IMG_5623.MOV`) and its poster is a little flat. Decided: leave it. Tone-mapping is in the Phase 5 ideas (roadmap table).
- **Where the checks' temp copies go (decided 2026-12-07):** C: is almost full (about 12 GB free) and each copy is 4.7 GB, so the visual checks put their copies on D:, not in %TEMP% on C: (`PL_VISUALCHECKS_FOLDER` chooses another place). Since 2026-12-20 (owner's rule: everything of the project inside the repo) the folder is `.local\PhotoLibrary.VisualChecks` inside the repo (git-ignored), first it was `D:\Workspace\PhotoLibrary.VisualChecks` next to the repo. The 100 ms limit of check 2.4 stays. After the change check 2.4 passed in its one run (Release 58.2 to 58.7 frames/s, slowest frame 84 ms). One run does not prove the cause (a copy on C: plus Windows Defender was only a guess); if a single slow frame comes back, look again.
- **Phase 2 is done.** Next: Phase 3, the Android app.

- **Phase 3 is done (2026-12-18).** Gate 3.9c passed with one known cosmetic exception (rule R5, navigation pill on tablets in landscape P9L/P10L, intermittent on the emulator; see Backlog). Details: `docs/tasks/3.9-phase-3-gate.md` section 11. Next: Phase 4.
- **Phase 4A is done (2026-12-20).** Gate 4.5 passed (release 0.1.0, tag `v0.1.0`). Findings went to the README (Smart App Control) and the Backlog (code signing, Part B on another PC, Jio router steps). The other Phase 4 ideas are in the Backlog.

### Phase 3 note: when a backup is complete

The last tus PATCH does not say whether the server kept the file (see "Confirming an upload").
The phone shows **"Backup complete"** only after `assets/check` has confirmed every photo of the
backup. If any hash is still missing, the phone shows how many photos are not backed up yet and tries them again.

**Decided 2026-12-07: a photo deleted forever is NOT uploaded again.** The server remembers the fingerprints of photos
deleted forever, and `assets/check` does not count them as missing (task 3.6). (Before this, a photo in the trash counted
as "already backed up", but after delete forever the server no longer knew it, so the phone would upload it again.
Found in task 2.6.)

### Phase 3 plan

Tasks 3.1 to 3.9 and the owner's decisions (D1 to D7, 2026-12-07) are in `docs/tasks/3.0-phase-3-overview.md`. In short:
package id `com.suhel.photos` (never changed); lowest Android version 10; "Backup now" takes all photos and videos on the
phone; no backup without the photo location permission (else Android removes the GPS data while the app reads the file);
backup runs in a foreground service; the gate run uses a new, separate storage folder.

Progress:
- **3.1 done (2026-12-07):** the app project runs on the phone; phone check `3.1`.
- **3.2 done (2026-12-07):** connect by typed address, login, tokens in Android secure storage, log out, plain `http` for the
  home network only, the server id check before any token is sent (`ServerTrust`), phone check `3.2` passes. Details and
  results: `docs/tasks/3.2-connect-and-login.md`.
- **3.3 done (2026-12-08):** photo grid, viewer, video, Download, Trash and the Back button in the app; Back on a root screen moves the app to the background. Phone checks 3.1, 3.2 and 3.3 pass, web checks 2.4, 2.5 and 2.6 pass, `dotnet test` passes (1,415 tests). Web check 2.4 was re-run alone on 2026-12-08 and passes (Release: steady scroll 58.5 and 57.8 frames/s, fast jumps 59.1 and 58.7, slowest frame 50 to 84 ms; limits unchanged). The earlier fail was the busy computer, not the code. Later the same day, task 3.3e (arrow buttons hidden on touch screens, smooth swipe) and task 3.3f (a tap on the picture hides and shows the bar; zoom with double tap, pinch, pan and the sharper original; the "Loading..." text stays when the bar is hidden) were added; the owner's Release phone test of 3.3f passed on 2026-12-08, `dotnet test` passes (1,556 tests) and checks 2.4, 2.5 and 3.3 pass. Details: `docs/tasks/3.3-photos-in-the-app.md` ("3.3d result", "3.3e result", "3.3f result").
- **3.4 done (2026-12-08; all checks pass, the owner's own phone test is still to do):** the app shows "Server is on" /
  "Server is off · last seen 18:42" in a chip on Photos, Trash and Settings (grey, calm, no error words), checks every 30 s
  while it is on the screen (not in the background), goes on by itself when the server is back (the grid loads what
  failed, empty thumbnails load again), keeps "last seen" through an app restart, and Settings shows the free space from the
  new `GET /api/v1/server/status` (login needed; see the API table). Phone check `3.4` (its own small library, 73 steps)
  passes; phone checks 3.1 (16), 3.2 (78) and 3.3 (200) pass; web checks 2.4, 2.5 and 2.6 passed after the last web change
  (3.4c) and were not run again (3.4d changed only the check tool, its tests and docs); `dotnet test` passes (1,686 tests).
  Details, timings and what changed from the plan: `docs/tasks/3.4-online-status.md` ("3.4c result", "3.4d result").
- Next: 3.5 (pairing with a QR code). Plan approved 2026-12-08 with the owner's answers: `docs/tasks/3.5-qr-pairing.md`.
  3.5a (server) is done. Before 3.5b comes **task 3.R** (the app works on every screen: an Android 16 emulator as a
  second test device, screen edges, sizes from 320 px to tablets, landscape, text up to 200 %, check `3.R` on the Oppo and
  the emulator, `3.R-web`). Plan approved 2026-12-08 with the owner's answers: `docs/tasks/3.R-every-screen.md`.
  **Task 3.R is done (2026-12-10):** 3.Ra to 3.Re built, the final gate passes on the Oppo and on the emulator (all phone checks, `3.R`, `3.R-web`, 2.4, 2.5, 2.6). Result and measured times: "Final result of 3.Re" in that file. Next: 3.5b (the QR web page).
  **Task 3.5 is done (2026-12-10, waiting for the owner's review):** 3.5a to 3.5e built; the login endpoint got a per-address limit (`Auth:LoginAttemptsPerMinute`, default 20) and both apps show a calm "Too many tries" text for a 429; check 3.5 (parts A, B, C) found and fixed a crash (Back in Google's scanner); the final gate passes (`dotnet test`, 3.5, 3.1 to 3.4 on the Oppo, 3.R on the Oppo and the emulator, 3.R-web, 2.3, 2.5, 2.6). Result: "Built in 3.5e" in `docs/tasks/3.5-qr-pairing.md`.
  **Task 3.6 is done (2026-12-11, waiting for the owner's review):** a photo deleted forever stays deleted. 3.6a: the server remembers the fingerprint (table `DeletedFingerprints`, written in the same transaction that deletes the row, for "Delete forever", "Empty trash" and the 30-day removal), `assets/check` answers `Missing` and `DeletedOnServer`, uploads of such a photo get 409 (and are not saved if it was started before). 3.6b: `POST /assets/deleted/forget` (the way back), the library report counts the fingerprints per user, the two question texts say "It will not be backed up again from your phone", and check 2.6 has a new step (deleted, 409, forget, upload, back in the grid; plus the two items removed at start). Final gate passes: `dotnet test` (2,209), 2.6, 3.R-web, 3.3 and 3.R on the Oppo, 3.R on the emulator (P4, P8). The screen "Deleted on the server" with "Back up again" comes in 3.8. Result: "3.6 result" in `docs/tasks/3.6-deleted-forever.md`.
  **Task 3.7 is done (2026-12-11, waiting for the owner's review):** the backup engine of the phone app (list in SQLite, scan, fingerprints, server talk, tus uploads with resume, tries, waiting, pause, summary). 3.7a to 3.7c are PC-tested against the real server; 3.7d added a Debug-only engine page and phone check 3.7. Final gate passes: `dotnet build`, `dotnet test`, checks 2.4, 2.5 and 3.3 (the grid code changed), check 3.7 on the Oppo (104 checks, with the 4 GB file: 1 GB fingerprint in about 2 s, 4 GB in about 10.6 s, memory flat, grid scroll unchanged) and on the emulator (50 checks), check 3.1 (16) and check 3.5 Part C (22: the Release app has no engine page and no `PhotoLibrary.Backup.dll`). The check also found two small races in the photo grid (leaving Photos before it was ready), fixed. Result: "3.7d as built and 3.7 result" in `docs/tasks/3.7-backup-engine.md`.
  **Task 3.8 (backup on the phone) is DONE (2026-12-13, all checks pass; waiting for the owner's review and hand test):** 3.8a to 3.8e. Final gate: `dotnet build` (0 warnings), `dotnet test` (2,803), check 3.8 on the Oppo (A, B, C, D real Wi-Fi, R Release build; B3 real tap on Stop verified) and on the emulators (Android 16 A to C, Android 10 A), 3.1 to 3.4, 3.5 A, B (Google scanner on the Oppo) and C, 3.7, and 3.R on the Oppo and on the Android 16 emulator (every pretend phone, camera shape and navigation style) on the final code. Fixes found by the gate: list titles wrap, system bar icon colours (also on tablets on their side), the scanner module is checked and installed before scanning, and the B3 check's unfold gesture. Details and the hand-test list: `docs/tasks/3.8-backup-on-the-phone.md` (section 14).
  **Open items:**
  - Flaky test: `DatabaseStartupTests.Database_has_table` failed once because a temp folder was still in use; make its temp folder cleanup reliable.

### Phase 4A plan

Approved 2026-12-18 with the owner's answers Q1 to Q10. Details, sub-steps, checks and the answers:
`docs/tasks/4.0-phase-4a-overview.md`. In short:
- **4.1** Windows service + installer: 4.1a the server runs as a Windows service, with a small start-up log in
  `%ProgramData%\PhotoLibrary\logs` (and the dev server stops reading the real `%ProgramData%` config), 4.1b
  self-contained win-x64 build, 4.1c Inno Setup installer (service account `NT SERVICE\PhotoLibrary`, delayed automatic
  start, restart on failure, firewall rule Private only, port 5080, uninstall keeps the photos), 4.1d check `4.1` + task
  gate (Part B, the real install, only with the owner present for the UAC prompt; otherwise "skipped: needs the owner").
- **4.2** Storage marker: 4.2a the rules (`photolibrary-library.json` + `LibraryId` in config), 4.2b wired into the
  start: a missing / wrong folder gives the "library not found" mode (clear message on the web page, `server/info` 503
  so the phone shows "off", re-check every 30 s, back by itself; never creates an empty library), 4.2c task gate.
  Moving the library is a written manual guide (README); the automatic move is in the Backlog.
- **4.3** Content-Security-Policy: 4.3a server header, 4.3b the same policy in the phone app's page + task gate.
- **4.4** README (SmartScreen warning, manual move guide, router DHCP reservation guide, 4 GB video note) and Windows
  release steps (a plain installer file on a USB stick, no GitHub Releases): 4.4a, 4.4b.
- **4.5** Phase 4A gate: 4.5a gate sheet + automated part, 4.5b the owner's install on the old Windows 11 laptop
  (library on its 300 GB partition; a USB stick library for the missing-disk test), 4.5c results; after it passes,
  `D:\PhotoLibraryPhase3Gate` is deleted.

### Phase 4C plan

Written 2026-12-20 from the owner's decisions C1 to C7; **approved 2026-12-20 with the owner's answers Q1 to Q11**
(all sub-steps are priority). Details, sub-steps 4.6a to 4.6j, the access rules, API and database changes:
`docs/tasks/4.6-phase-4c-overview.md`. In short: the admin runs the server only and never sees photos; members join by
an invite QR code (60 minutes, works once); an admin users page (quota, turn off / on, reset password, sign out, delete
only when empty); "change my password" for everyone on the web and the phone; `.devdata` is converted once by a
developer tool (dev user becomes a member, new admin), after a backup copy in `.local`; release 0.2.0.

## Risks and open decisions

- Scope creep -> stick to the gates.
- Android background limits -> "Backup now" first.
- HEIC/HEVC in browsers -> WebP previews, video posters.
- Tokens in localStorage can be read by a script that runs inside our page (XSS) -> the pages show no HTML from
  users and Blazor escapes all text; add a Content-Security-Policy header later (Phase 4, packaging).
- SQLite on HDD during big import -> WAL, batched inserts, background thumbnails.
- Single disk -> export to second drive (Phase 5).
- Storage folder changes after setup (the wizard cannot do it; not built):
  - Moving the whole folder and editing `StorageRoot` (server stopped) should work: database paths are relative, and the
    database and signing key move with the folder. Not tested yet.
  - `StorageRoot` changed to a new empty folder: the server starts with an empty library and the wizard appears again.
    The old photos stay untouched in the old folder. Confusing, but nothing is lost.
  - Drive missing at start: on Windows a missing drive letter stops the server (safe). On Linux an unmounted disk leaves
    an empty mount folder, so a new empty library is made on the system disk. A real risk for Raspberry Pi users.
  - Phase 4A (task 4.2): a "storage marker" (a library id in the folder and in the config) so the server refuses a
    wrong or empty folder ("library not found" mode), and a written manual move guide in the README. The automatic
    "Move library" is in the Backlog.
- Android developer verification (global 2027) -> installing over USB with `adb` keeps working for development. Before
  the app goes on family phones: a release signing key (outside the repo, with a backup copy) and a free "limited
  distribution" account (up to 20 devices). See D2 in `docs/tasks/3.0-phase-3-overview.md`.

Open: app name, license (MIT or AGPL-3.0), iOS scope, public or private repo, default port.

## Backlog

Small things to look at later; no phase owns them yet.

**IMPORTANT: HTTPS on the home network (encrypt all traffic, pinned to the server key)** (owner, 2026-12-26). **Now task 5.4, plan approved 2026-12-30: `docs/tasks/5.4-https-at-home.md`.** Today the phone and the web
app talk to the server over plain `http` at home, so someone who can listen to the Wi-Fi traffic can read logins, tokens and photos. The
app should use `https` and accept only the server whose key it saved (the key pair of task 4.9, `docs/tasks/4.9-find-the-server.md`).
Open question for its plan: browsers show a warning for a home server's own certificate.

**From the plans of tasks 5.3 and 5.4 (owner, 2026-12-30):**
- **A lost login by bad luck: the server accepts the last old token once more** (option B of question A7 in `docs/tasks/5.3-automatic-backup.md`). Each refresh token works once; when the Wi-Fi drops exactly between the
  server's answer and saving it, the phone is logged out. Accepting the last token once more is friendlier, but a stolen token is harder to notice, and it needs a database change. The 3-night Oppo trial (5.3f)
  counts how often it happens: decide with those numbers.
- **IMPORTANT: "last backup of each phone" on the admin's Users page.** It is the only way to notice a phone whose maker stops the app completely (then the reminder on the phone cannot come either).
- **A real certificate for browsers** (own internet name, or Tailscale): options E and F in section 4 of `docs/tasks/5.4-https-at-home.md`.

**After the 5.3f trial (owner, 2026-12-31):**
- **Only `adb` may call `DebugBackupReceiver`** (found by the security review of the changes since v0.5.0). Debug builds only, never the release app: the receiver is open to every app on the phone, and its `pair` command pairs
  without asking, so another app on a test phone could point the app at its own server. Fix: require a permission that `adb` holds (`android.permission.DUMP`), with a test. Not changed during the trial.

**From the night of 2026-12-30 to 2026-12-31 (owner, 2026-12-31):**
- **A reminder for a phone with "Wi-Fi only" that is never on Wi-Fi.** Android starts no automatic backup job on such a phone, so the 5-day reminder of task 5.3 cannot come either.
- **Admin pages inside the phone app** (users, invites, report, recovery code, phone connections).

**The server's key file on another drive** (owner, 2026-12-29): a key file (`data/server-identity.key`) that is copied to another drive can keep
rights that are too wide (other accounts can open it), and the server only writes a warning in its log, which nobody sees. The likely reason, NOT
proven: the drive gives accounts only "Modify" rights, which do not let the server change the file's rights. To do: prove the reason, then
decide what the server should do (`Core/Auth/PrivateFile`, `ServerKeyStore`).

**From the owner's backup hand test (2026-12-29):**
- **Phone app: say "You're not on your home Wi-Fi" instead of "Server is off"** (owner, 2026-12-29): when the phone is not on the home Wi-Fi (for example on mobile data), show a clear message like "You're not on your home Wi-Fi" instead of "Server is off". Not built yet.
- **"Don't show again" for files the server does not accept** (for example `.psd`): today every run counts them again as "Not accepted" and ends with "Backup finished · N item(s) could not be backed up". A choice on the "Not accepted" list to stop counting (and showing) a file, or a kind of file, from then on; it should be possible to undo it.

**From task 5.1, select many photos (owner's answers Q1 and Q7, 2026-12-28):**
- **Day headers in the photo grid**, like Google Photos; a tap on one selects that day. What it needs: `docs/tasks/5.1-select-many-photos.md`, section 3.
- **Long press in the web app on a phone's browser** (owner, 2026-12-28): today only the phone app has the long press and the drag; the browser has the Select button. The code is shared (`LongPressSelects` of `TimelineGrid`); what is missing is a check in real phone browsers (their own picture menu at a long press).
- **Selection bar at 200 % text** (owner, 2026-12-28, found in gate 5.1h): the sentence "You can select up to…" makes the bar so tall that it covers the first month's checkbox at the top of the page, until the next change of the selection.
- **Select many in the Trash page** (restore many, delete many forever). The server's "restore many" comes with task 5.1.
- **Check 5.1 Part A: the keyboard-focus step failed once (focus after Cancel)** (owner, 2026-12-29). Step 6 "after Cancel the focus is back on the photo that had it" failed in 1 of 3 runs on 2026-12-29 and passed in the other two; the code it tests was not changed. The step now prints which element had the focus when it fails: look at that the next time, then decide whether the page or the check waits too little.

**Clean-up (owner, 2026-12-20):**
- **Every test cleans up its temp folders.** Unit tests may keep using `%TEMP%` (the only place outside the repo they may
  write), but many leave their folders behind: on 2026-12-20 `%TEMP%\PhotoLibraryTests` held 9,461 old files, and
  `PhotoLibrary.Backup.Tests`, `PhotoLibraryCheckTests` and `pl-*-tests-*` folders were left too. Each test (or its class
  fixture) should delete what it made, also when it fails, and a test could check that `%TEMP%\PhotoLibraryTests` holds no
  folder older than the test run.

~~**Daily database backup copy** (owner, 2026-12-20)~~: **done 2026-12-27** (see "Storage design", Rules).

**From the Phase 4C plan (owner's answers Q4, Q5, Q7, Q9, 2026-12-20; to be done after 4C if wanted):**
- **A second admin** ("make admin" button). Phase 4C has exactly one admin, made by the setup wizard (Q4).
- **Forced password change after a reset.** Now the admin types a new password and tells the person; the person can change it at once on the web or in the app, but nothing forces it (Q5).
- ~~**A forgotten admin password: a reset that works only on the server PC.**~~ **Done as task 4.10** (release 0.4.1): the recovery code and the reset on the server PC, `docs/tasks/4.10-forgot-admin-password.md`.
- **The admin signs out ONE phone** of a member (now: all phones, or the member uses "That was not me" for one phone) (Q9).

**From the Phase 4C gate (owner's choice, 2026-12-21):**
- **Add the new 4.6 phone screens to check 3.R** ("Create your account", "Change password", the admin-account message on Login, the
  "This account is turned off" Login). Check 4.6 Part B shows them with real taps and screenshots, but 3.R does not yet run the
  rules R1 to R9 on them at every pretend phone (about the size of the Backup-tab addition of task 3.8e).
**From Phase 4, not in Phase 4A (moved 2026-12-18):**
- **"Library not found" mode re-reads the config file** (found in 4.2b): the 30-second recheck uses the `StorageRoot` and
  `LibraryId` read at start, so a fixed config file needs a restart of the service. Re-reading the file in the recheck would
  make the page recover after the owner edits the config, too.
- **Automatic Move library (copy and verify from an admin page)**: the server copies the library to a new folder
  (database with the SQLite backup API), checks file count, sizes and the marker, switches `StorageRoot` and restarts;
  the old folder is left untouched. Phase 4A only has the written manual move guide (owner's answer Q4, 2026-12-18).
- **Second copy of the photos** (export / mirror to a second drive; one disk is not a backup). Was a Phase 5 "export" idea.
- **Downloads made by the app count as backed up at once** (T20, finding 2: the server sends Sha256 in the photo list;
  the app keeps a download note and checks it against the real file before it counts).
- **Android developer verification (global 2027): must be done before 2027**, before more family phones get the app
  (a free "limited distribution" account, up to 20 devices; see D2 in `docs/tasks/3.0-phase-3-overview.md` and item 8 in
  `docs/tasks/3.9-phase-3-gate.md` section 5).
- ~~**In-app fix for a changed PC address**~~: **done as task 4.9** (release 0.3.0): `docs/tasks/4.9-find-the-server.md`.
- **Phone address QR on the web page, scanned to reconnect** (owner, 2026-12-26): the web app shows a QR code with only the server's
  address and server ID (no login code). A phone that is already logged in scans it and keeps its login. For homes where the automatic
  finding of task 4.9 does not work (for example a router that blocks multicast).
- **Jio address reservation guide** (owner, 2026-12-26): step-by-step instructions with the real menu names of a Jio router. Do it together
  with "Check the README's Jio Fiber address reservation steps" below.
- **Linux package** (self-contained .tar.gz + install script, systemd unit, x64 and ARM64 / Raspberry Pi). The storage
  marker of 4.2 already covers the "unmounted disk" risk there.
- **Docker** image + docker-compose.yml (storage root as a volume).
- **Faster cold start of the app** (about 3 to 4 s in T21; AOT / startup tracing).
- **Videos over 4 GB** are "Too big" forever (`MaxUploadSizeMb` 4,096): a higher limit, or keep it (Phase 4A only says so in the README).
- **FFmpeg licence decision:** the owner decided on 2026-12-26 that the installer brings FFmpeg. Which build and what its licence
  asks: plan `docs/tasks/4.8-ffmpeg-in-the-installer.md` (release 0.2.2; our own small LGPL build, its source and licence inside the
  installer). **Done** (4.8d, 2026-12-26); release 0.2.2 was built from `e6f7123` (4.8e).
- **Pictures for AV1 videos** (owner, 2026-12-26): FFmpeg's own AV1 reader needs a graphics card, so AV1 needs a build with the dav1d
  library. The small build of task 4.8 does not have it. Until then AV1 videos become "failed" and need "rebuild thumbnails" (below) afterwards.
- **A clear warning on the admin Report page when FFmpeg is missing** (owner, 2026-12-26): today the page only shows videos as "waiting", so
  nobody sees why. It should say that FFmpeg was not found, how many videos wait for it, and what to do.
- **README steps for FFmpeg** (owner, 2026-12-26): how to check that it works, and how to use your own FFmpeg (`FfmpegPath`; a Windows
  service does not see a user's PATH).
- **A "rebuild thumbnails" action for failed videos** (owner, 2026-12-26): sets Failed videos back to Pending, so they are tried again
  (for example after an FFmpeg update). Belongs with "Rebuild all thumbnails" in "Phase 2, admin pages".
- **Done (4.8d, 2026-12-26):** **Run check 4.1 Part B once from a NON-Administrator shell** (owner's choice, 2026-12-19), to prove the UAC self-restart path:
  check 4.1 starts check `4.1-service` with `runas`, the owner clicks Yes, the lines come back through `part-b.log`. In 4.1d the
  shell was already Administrator, so Part B ran in the same process and this path never ran for real (only its command line is
  unit-tested).
- **Run check 3.5 Part C in the Phase 4A gate** (owner's choice, 2026-12-20): the Release app has no scan-file code, no engine page, no
  engine host and no `PhotoLibrary.Backup.dll`. Not in the 4.5a run (not in the owner's list).
- **Run the Android 10 emulator in the Phase 4A gate** (owner's choice, 2026-12-20): check 3.8 Part A on `PL_Pixel5_API29`
  (`PL_EMULATOR_AVD=PL_Pixel5_API29`, the native path). Not in the 4.5a run (not in the owner's list).
- **Code-sign the installer and the server exe so Smart App Control and SmartScreen don't block them** (found in the 4.5b gate, 2026-12-20: Smart App Control blocked the installer with no "Run anyway" and had to be turned off; the README now explains it).
- **Done (4.8d, 2026-12-26, on the second PC):** **Run check 4.1 Part B on a separate PC or a virtual machine, because the dev PC now has a real installation** (it refuses to start next to one).
- **Check the README's Jio Fiber address reservation steps on a real Jio router** (not done in the 4.5b gate, 2026-12-20).
- ~~**Investigate the one-time failure of `InviteCode_IsNeverStored`**~~ (Server.Tests, seen once on 2026-12-26 in a full `dotnet test` run during 4.8d):
  **cause found and fixed 2026-12-27.** Only the test was wrong, not the server. The test listed the database files (`library.db`, `-wal`, `-shm`) and then read
  them. Other tests that end at the same moment call `SqliteConnection.ClearAllPools()`, which closes the idle connections of ALL test servers in the process; SQLite
  then deletes `-wal` and `-shm`, and the read failed. In an experiment the same reads failed 17 times in 1,000 with that call running next to them, and 0 times in 1,000
  without it. The message of the first failure was lost, so this is the cause that fits, not a proof about that one run. Fix:
  `Server.Tests/Database/DatabaseFiles.cs` reads everything again when a file disappears; `DatabaseFilesTests` makes it happen every time.

- Investigate the file-proxy download variance (876 ms through the app vs ~10 ms from the server in gate 3.9c). (Gate 3.9c, check 3.3
  step A6l: a 3.8 MB original took 876 ms through the app's file proxy in one run and 262 to 577 ms in the next, while the server alone sends
  it in about 10 ms; details in `docs/tasks/3.9-phase-3-gate.md` section 11.)
- **Rare native crash in libmonosgen after force-stop and restart** (seen once in the Debug app in gate 3.9c attempt 7: SIGSEGV, null pointer,
  5 s after the start that followed a force-stop, on a WebView worker thread running C# code; never again in 29 more kills; the library has
  no symbols, so the function is unknown; logs in `.local\PhotoLibrary.VisualChecks\gate-3.9c\attempt8` (moved there from `D:\Workspace\PhotoLibrary.VisualChecks` on 2026-12-20); details in
  `docs/tasks/3.9-phase-3-gate.md` section 11). The owner accepted it as a known Debug-app risk. **If it ever happens again, it becomes top priority.**
- **Navigation pill pale or missing on tablets in landscape (P9L/P10L), intermittent, emulator; two fixes tried (3.8d, 3.9c); revisit with a real tablet.**
  Rule R5 of check 3.R; a known cosmetic exception of gate 3.9c for P9L and P10L only (details in `docs/tasks/3.9-phase-3-gate.md` section 11.x).
