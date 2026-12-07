# Codebase Map
_Last updated: 2026-12-07 (Phase 3: tasks 3.1, 3.2a-c, 3.3a-b done; task 3.3c: Back rules and Download in the app)_

## Stack
- .NET 10 (SDK pinned in `global.json`), C#, nullable on, warnings are errors (`Directory.Build.props`)
- Package versions in one place: `Directory.Packages.props` (central package management)
- ASP.NET Core minimal APIs, Blazor WebAssembly, EF Core + SQLite, tusdotnet, Magick.NET, MetadataExtractor, Serilog, xUnit
- Local tool: `dotnet-ef` (`dotnet-tools.json`)
- Solution file: `PhotoLibrary.slnx` (new XML format)

## Structure
- `src/PhotoLibrary.Server` — host, REST API `/api/v1`, tus uploads, background jobs, serves the web app
- `src/PhotoLibrary.Core` — business logic with no ASP.NET Core / EF Core refs (guarded by `tests/PhotoLibrary.Core.Tests/ArchitectureTests.cs`)
- `src/PhotoLibrary.Data` — `PhotoLibraryDbContext`, entities, migrations
- `src/PhotoLibrary.Contracts` — DTOs shared by server and clients, one folder per API area
- `src/PhotoLibrary.UI` — Razor Class Library: shared components + login/token logic (reused by mobile later)
- `src/PhotoLibrary.Web` — Blazor WASM app: pages, layouts, browser-only services
- `src/PhotoLibrary.Mobile` — the Android app (.NET MAUI Blazor Hybrid, Android only); see "Mobile app (Phase 3)"
- `tests/` — Core.Tests, Server.Tests (WebApplicationFactory), UI.Tests, VisualChecks.Tests, Mobile.Tests
- `tools/PhotoLibrary.UploadTool` — CLI that uploads a folder over tus (used for the Phase 1 gate)
- `tools/PhotoLibrary.VisualChecks` — Playwright screenshot checks, one class per task in `Checks/`; `TempServer.cs` starts (and can restart) a real server on an empty temp folder with its own config file, for wizard checks; `PublishedServer.cs` publishes a Release build and runs it on a temp copy of `.devdata` (`StorageCopy.cs`) on a free port, for check 2.4; `CopyServer.cs` runs the built Debug server on such a copy, for checks 2.6 (deleting) and 2.7 (`StopKeepingCopyAsync` stops it but keeps the copy, so a second server can start on it). `Phone/` has the helpers of the phone check 3.1 (see "Mobile app (Phase 3)"). `StorageCopy` makes `2.4-<id>` / `2.6-<id>` / `2.7-<id>` folders in the check folder `PhotoLibrary.VisualChecks` (see "Where the temp copies go" in docs/codebase-map.md) and copies the database with the SQLite backup API. Helpers for check 2.7: `CopyDatabase.cs` (SQL on a copy), `TusUpload.cs` (uploads a made-up file over tus), `FfmpegTools.cs` (ffmpeg/ffprobe on the PATH: makes test clips, reads a video's upright size)
- `docs/plan.md` — full plan; `docs/tasks/` — detailed notes for bigger tasks (2.2f, 2.3, 2.4, 2.5, 2.6, 2.7; Phase 3 overview `3.0-phase-3-overview.md`; 3.1, 3.2; plan of 3.3 `3.3-photos-in-the-app.md`)

## Entry points
- `src/PhotoLibrary.Server/Program.cs` — loop: build host, run, restart in-process after the setup wizard picks storage
- `src/PhotoLibrary.Server/ServerHost.cs` — builds the app in **setup mode** (no StorageRoot) or **normal mode**; registration order matters
- `src/PhotoLibrary.Server/Api/ApiRoutes.cs` — maps every endpoint group under `/api/v1` (auth required by default)
- `src/PhotoLibrary.Web/Program.cs` — WASM startup: token store, AuthSession, ApiClient, auth state provider
- `src/PhotoLibrary.Web/App.razor` + `StartGate.razor` — router; gate (reads `ServerInfoState`) sends user to the setup wizard (`/setup`) / login / app

## Feature areas

### Configuration
- `Server/Configuration/ConfigurationSetup.cs` — source order: appsettings → appsettings.{Env} → OS config file → `PHOTOLIBRARY_` env vars → command line
- `Core/Configuration/PhotoLibraryOptions.cs` (+ `...Validator.cs`) — StorageRoot, Port, limits, `FfmpegPath`, `VideoFrameTimeoutSeconds`; `AuthOptions.cs` for `Auth:*`
- `Core/Configuration/ConfigFileLocator.cs` — `%ProgramData%\PhotoLibrary\config.json` or `/etc/photolibrary/config.json`
- `Core/Configuration/ConfigFileWriter.cs` — writes the config file (used by the setup wizard)
- Defaults: `Server/appsettings.json`; dev StorageRoot `.devdata/` in `appsettings.Development.json`

### Setup wizard
- Storage step (setup mode, no StorageRoot yet):
  - `Server/Setup/SetupModeSetup.cs` — services + endpoints when no StorageRoot is set (`ServerMode`)
  - `Server/Setup/StorageEndpoints.cs` → `StorageChoiceService.cs` → `Core/Storage/StorageFolderCheck.cs`, `StorageDrives.cs`
  - `Server/Setup/ServerRestart.cs` — flag read by `Program.cs` to restart in normal mode
- Admin, server name, storage limit (normal mode): `Server/Api/SetupEndpoints.cs` (`POST /setup`, `GET /setup/state`) → `Server/Auth/SetupService.cs` (checks name + limit, saves all in one transaction)
- Server name + wizard storage limit live in the `ServerSetting` table: `Server/Settings/ServerSettingsService.cs` (keys in `ServerSettingKeys`; a `MaxStorageGb` in config wins over the wizard's)
- `ServerId` (task 3.2a): a random Guid in the same table, made ONCE by `ServerIdHostedService` (in `Settings/SettingsSetup.cs`, runs right after the database is ready, so before any request), read by `GET /server/info` (`ServerInfoResponse.ServerId`; null in setup mode). It moves with the library folder. The app name lives in `Contracts/Server/ProductInfo.cs` (`AppVersion.ProductName` points to it); the apps compare it with `server/info`'s `Name`
- Last page: `GET /api/v1/admin/phone-addresses` → `Server/Networking/PhoneAddressService.cs`
- DTOs: `Contracts/Setup/` (storage step), `Contracts/Auth/SetupRequest.cs`, `Contracts/Admin/PhoneAddressesResponse.cs`
- Web, rules in plain C# (testable): `UI/Setup/SetupWizard.cs` (5 steps, validation, restart wait, login at the end) ← `SetupClient.cs` (API calls, results as `ApiOutcome`); `UI/Auth/ServerInfoState.cs` (last server/info, shared with `StartGate`)
- Web, screens: `Web/Pages/SetupPage.razor` (`/setup`, shows the wizard state) + `Web/Pages/Setup/` (`StorageStep`, `AdminStep`, `LimitStep`, `NameStep`, `DoneStep`, `FolderReport`, `FieldError`); layout `Web/Layout/WideCenteredLayout.razor`
- Visual check `2.3` (`Checks/SetupWizardCheck.cs`, no login): whole wizard at desktop + phone size, each on a fresh `TempServer`; also the API after setup and (desktop) a real restart of the server process. Run `dotnet build` first; it needs the port of `--server` free

### Storage
- `Core/Storage/StorageLayout.cs` — the ONLY place that builds folder paths inside StorageRoot (library, thumbs, uploads/tmp, data, backups, logs)
- `Core/Storage/LibraryPathBuilder.cs`, `SafeName.cs`, `LibraryRelativePath.cs` — server-built original paths
- `Core/Storage/StorageInitializer.cs`, `DiskSpace.cs` / `IDiskSpace.cs` — create folders, free-space checks
- `Server/Storage/StorageSetup.cs` — DI registration

### Database
- `Data/PhotoLibraryDbContext.cs`, `Data/Entities/` (AppUser, Asset, Device, RefreshToken, ServerSetting)
- `Data/DatabaseConnection.cs` (WAL), `DatabaseInitializer.cs` (migrate on start), `Server/Database/DatabaseSetup.cs`

### Auth
- `Server/Api/AuthEndpoints.cs`, `SetupEndpoints.cs` (first admin account) → `Server/Auth/LoginService.cs`, `SetupService.cs`, `TokenIssuer.cs`
- `Server/Auth/AuthSetup.cs` — JWT bearer config; key from `Core/Auth/SigningKeyStore.cs`
- `Core/Auth/RefreshTokenGenerator.cs`; `Core/Auth/FileUrlSigner.cs` — signed file links (no token in URL)
- Client side: `UI/Auth/AuthSession.cs` (login/refresh, cross-tab lock) → `AuthorizingHandler.cs` → `ApiClient.cs`; `PhotoLibraryAuthStateProvider.cs`
- Browser bits: `Web/Auth/LocalStorageTokenStore.cs`, `BrowserCrossTabLock.cs`, `wwwroot/js/cross-tab-lock.js`

### Uploads (tus)
- `Server/Uploads/UploadSetup.cs` — tus endpoint `/api/v1/uploads`, owner check, start checks, on-complete hook
- `UploadStartChecker.cs`, `UploadLimitService.cs` (+ `Core/Uploads/UploadLimits.cs`) — checks before bytes arrive; server limit = `ServerSettingsService.GetEffectiveMaxStorageGbAsync`
- `CompletedUploadSaver.cs` → `UploadIngestService.cs` — hash, EXIF date (`Core/Assets/TakenDateReader.cs`), move into library, DB row
- `UploadCleanup.cs` — expired uploads; `UploadStore.cs`, `UploadFileId*.cs` — tus file store
- Dedup before upload: `Api/AssetEndpoints.cs` → `Assets/AssetCheckService.cs` (hashes in `Core/Assets/Sha256Hash.cs`)

### Assets, files, timeline
- `Server/Api/AssetEndpoints.cs` → `Assets/AssetCheckService.cs`; paging via `Core/Assets/AssetPageCursor.cs`
- `Server/Api/FileEndpoints.cs` → `Assets/AssetFileService.cs`; links made by `Assets/FileUrlService.cs`
- `Server/Api/TimelineEndpoints.cs` → `Assets/TimelineService.cs` (+ `Core/Assets/TimelineMonth.cs`)

### Trash (task 2.6, done)
- `Server/Trash/TrashService.cs` — move to trash, restore, trash list (one UPDATE each, no file touched); endpoints `DELETE /assets/{id}`, `POST /assets/{id}/restore` (`Api/AssetEndpoints.cs`), `GET /trash` (`Api/TrashEndpoints.cs`)
- `Server/Trash/TrashPurger.cs` — the ONLY code that deletes an original: note → safety checks → original → thumbnails → row; `DELETE /trash/{id}`, `POST /trash/empty` (`Api/TrashEndpoints.cs`)
- `Server/Trash/TrashPurgeHostedService.cs` — first pass in `StartAsync` (before requests), then every `TrashPurgeIntervalMinutes` or when `TrashSignal` rings; `TrashSetup.cs` registers it all (after the startup check in `ServerHost`)
- `Server/Background/WakeSignal.cs` — shared "wake up" bell (`ThumbnailSignal`, `TrashSignal`)
- `Core/Trash/TrashRules.cs` — due date, days left; settings `TrashDays`, `TrashPurgeIntervalMinutes`
- `Asset.PurgeRequestedAtUtc` — the "delete forever has begun" note (see the safety table in `docs/tasks/2.6-trash.md`)
- `Server/Assets/AssetSummaries.cs` — row → `AssetSummary`, shared by timeline and trash
- Client (plain C#, tested): `UI/Trash/TrashClient.cs` (move to trash, restore, list, delete forever, empty), `UI/Trash/TrashState.cs` (the Trash page's rules: pages, restore / delete forever / empty, per-item busy, errors); `TimelineState.Remove(id)` takes an item out of the grid (month count, empty month, late pages cannot bring it back); `ViewerState.DeleteCurrentAsync` shows the next / previous item, then removes the deleted one (`DeleteResult.DeletedAndClosed`: the page must go back in the history)
- Screens (2.6d): `UI/Components/ConfirmDialog.razor` + `wwwroot/js/dialog.js` (one question dialog on the native `<dialog>` + `showModal()`; Cancel has the focus; Esc / click beside it = Cancel; used by the viewer and the Trash page). Viewer: Delete button (`viewer-delete`) and Delete key (`viewer.js` → `PhotoViewer.OnDeleteRequested`) ask "Move to trash?" → `ViewerState.DeleteCurrentAsync`; `viewer.js` ignores all its keys (and swipes on the dialog) while a `dialog[open]` exists. Last item deleted → the viewer closes itself; `TimelineGrid.OnStateChanged` sees "viewer closed while `_historyEntry` is still true" and goes back one step in the history (not the viewer: it is already disposed and its token cancelled by then)
- Trash page: `Web/Pages/TrashPage.razor` (`/trash`) → `UI/Components/Trash/TrashGrid.razor` (makes its own `TrashState`; Restore, Delete forever (asks), Empty trash (asks with the count), Show more); words with numbers in `UI/Trash/TrashTexts.cs`. Top bar (`UI/Components/TopBar.razor`): "Photos" / "Trash" `NavLink`s (own row under 600 px). Styles: "Question dialog" and "Trash page" in `UI/wwwroot/css/photolibrary.css`
- Tests: `tests/PhotoLibrary.Server.Tests/Trash/`, `tests/PhotoLibrary.Core.Tests/Trash/`, `tests/PhotoLibrary.UI.Tests/Trash/`; the pretend server (`FakeTimeline`) has the trash routes and slow-answer gates
- Visual check `2.6` (`Checks/TrashCheck.cs`, needs the dev login; dev server on 5080 only for the login): it DELETES, so each size (desktop 1280x800, phone 390x844 touch) runs on its OWN fresh temp copy of `.devdata` (`StorageCopy`, prefix `2.6-`) with its own server (`CopyServer`: built Debug server, free port, `--AssetPageSize 5`, refuses a storage root outside the check folder `PhotoLibrary.VisualChecks` (see "Where the temp copies go" in docs/codebase-map.md)). Step 0 changes the copy with SQLite BEFORE the start (one item 31 days in the trash, one with the delete-forever note and its original already gone) and checks the first purge pass; then Delete in the viewer (photo, a playing video, the only item of a month, the oldest item; Cancel, Esc / tap beside it, confirm; button colours), Trash page, Show more (pages of 5), Restore, Delete forever (files + row + storage sum), Empty trash; at the end `.devdata/library` and `thumbs` must list the same files as before. The grid-vs-server comparison (`GridProblemAsync`) needs the cells of a month to be the FIRST N of the server's list (a tall month is only partly loaded), not all of them. Run `dotnet build` first. Found a real bug the unit tests missed (see `docs/tasks/2.6-trash.md`)

### Thumbnails (background)
- `Server/Thumbnails/ThumbnailHostedService.cs` → `ThumbnailJob.cs` → `ThumbnailService.cs` → `Core/Thumbnails/ThumbnailGenerator.cs`
- `ThumbnailSignal.cs` — wakes the job after an upload; `Core/Thumbnails/ThumbnailPaths.cs` (also `GetFramePath`: `thumbs/tmp/<id>-frame.png`), `ImageEngine.cs` (Magick.NET setup)

### Video posters (task 2.7, done; Phase 2 is finished)
- FFmpeg is optional. `Core/Video/FfmpegLocator.cs` finds it (setting `FfmpegPath` = folder or file; empty = PATH; a set-but-wrong setting = "not found", the PATH is NOT tried). `Server/Thumbnails/VideoToolsStarter.cs` (called in `ThumbnailHostedService.StartAsync`) runs `ffmpeg -version` once and writes ONE log line ("FFmpeg found: ..." or "FFmpeg not found: ... Video posters are skipped.", with the path when the setting is wrong); the answer is kept in the singleton `Core/Video/VideoTools.cs`
- `Core/Video/IVideoFrameReader.cs` (real: `FfmpegFrameReader.cs` over `ProcessRunner.cs`: ArgumentList, no shell, `file:` prefix, whole process tree killed on time limit / cancel) → `Core/Thumbnails/VideoPosterGenerator.cs`: frame at 1 s, else at 0 s, then the normal `ThumbnailGenerator` makes the WebP files; the temp frame is always deleted
- `ThumbnailService` takes videos only while `VideoTools.FfmpegFound`; `ThumbnailException` (broken video, `VideoFrameTimeoutSeconds` passed) → Failed; anything else (FFmpeg cannot start) → stays Pending. A video gets its upright Width/Height from the frame. `DurationSeconds` is still empty
- Tests: `Core.Tests/Video/` (`FakeVideoFrameReader`, shared with Server.Tests by a linked file; `RealFfmpegTests` use `[FfmpegFact]` = skipped without FFmpeg); `Server.Tests/Thumbnails/VideoPosterTests.cs`. `TestServerFactory` gives every test server "FFmpeg not found" (a wrong `FfmpegPath`) and the fake reader; a test calls `ThumbnailTestData.FfmpegWasFound(server)` to switch FFmpeg "on"
- Screens (2.7c): `AssetCells.KindOf` (in `UI/Timeline/MonthState.cs`) gives `VideoWithPoster` to a Ready video with a small link, `Video` (grey) to the rest. `MonthSection.razor` / `TrashGrid.razor` draw the picture + `.play-badge` (testids `cell-video-poster`, `trash-cell-video-poster`). `ViewerState.PosterUrl` / `PosterPlaceholderUrl` feed `<video poster>` and its CSS background in `PhotoViewer.razor`; `PreloadUrls` includes neighbour videos with a poster
- Visual check `2.7` (`Checks/VideoPosterCheck.cs`, needs the dev login and `ffmpeg` + `ffprobe` on the PATH; dev server on 5080 only for the login; run `dotnet build` first): ONE temp copy of `.devdata` (`StorageCopy`, prefix `2.7-`), two servers on it one after the other (`CopyServer`). Step 0 (SQL, before any server): every video Pending, no error, no size, poster files deleted. Part A, `--FfmpegPath <empty folder>`: the log says "FFmpeg not found" with that path; no "Thumbnails:" line, no error; report all Pending; grey `cell-video` cells; 3 made-up clips uploaded over tus (0.5 s, 3 s portrait with the turn flag, a broken one cut in half) stay Pending; one video goes to the trash; server stops, copy stays. Part B, FFmpeg from the PATH: "FFmpeg found"; all videos outside the trash Ready (about 15 s), broken clip Failed with a reason, the trashed one Pending; every poster: both links 200 WebP, at most 400 / 1920 px, upright like `ffprobe` (size + rotation), width/height filled in; desktop and phone: grid (picture + badge, grey cell for the failed clip), viewer (poster before Play, plays, phone: real touch swipe to the neighbour and back), Trash page (picture cell and grey cell), Restore (the Pending video gets its poster). At the end `.devdata/library` and `thumbs` must list the same files as before
- Details and decisions: `docs/tasks/2.7-video-improvements.md`

### Startup check
- `Server/StartupCheck/StartupCheckHostedService.cs` → `LeftoverUploadFinisher.cs`, `MissingRowRepair.cs` (fix state after a crash)

### Admin, server info, logging, network
- `Server/Api/AdminEndpoints.cs` → `Admin/LibraryReportService.cs`, `Networking/PhoneAddressService.cs` (admin role only)
- `Server/Api/ServerEndpoints.cs` — server info (anonymous; setup mode has its own in `Setup/StorageEndpoints.cs`); `Server/AppVersion.cs`
- `Server/Logging/LoggingSetup.cs`, `RequestLogLevel.cs`, `SignatureRedactor.cs` (hides link signatures in logs)
- `Server/Networking/PhoneAddresses.cs` — LAN addresses (start log + `PhoneAddressService`); the adapter list is a DI `Func` that tests replace with a fake network

### Photo grid (task 2.4, done)
- Screen: `Web/Pages/Home.razor` ("Photos" + `<TimelineGrid />`) → `UI/Components/Timeline/TimelineGrid.razor` (makes its own `TimelineState`, owns the JS watcher, loads months, runs the loader) → `MonthSection.razor` (one month; plain-markup cells; drawn again only when its `Version` changed)
- Browser side: `UI/wwwroot/js/timeline.js` (served as `_content/PhotoLibrary.UI/js/timeline.js`) — IntersectionObserver (one screen margin) reports months / "rest of month" blocks near the screen, ResizeObserver reports the grid width. Styles: "Photo grid" in `UI/wwwroot/css/photolibrary.css` (gap 4 px, header 40 px: keep in step with `GridLayout`)
- Visual check `2.4` (`Checks/TimelineCheck.cs`, needs login, dev server running): steps 1-6 on the dev library (months order + counts, columns, squares, thumbnails, page height stable, multi-page month with `--AssetPageSize 5`, videos; lazy-loading steps skip themselves on a short library; the multi-page month step needs the dev server started with `--AssetPageSize 5` when no month is bigger than one page, and a month taller than the screen only loads while the page scrolls down through it: the step does that). Step 7 (`Checks/BigLibraryStep.cs`): a made-up library of 120 months x 800 items (`FakeLibrary.cs`, answered by Playwright routes) on the Debug dev server AND on a Release build (`PublishedServer`, ~30 s to publish); scroll timing (`FrameStats.cs`): Debug is printed, **Release is PASS/FAIL** (at least 55 frames/s and no frame over 100 ms, steady scroll and jumps, both sizes). `PageLogin.cs` logs in through the page (any server)
- `UI/Timeline/FileLinks.cs` (tasks 3.3a/3.3b) — keeps the file links of the server (`/api/v1/files/...?u=&v=&exp=&sig=`) as APP-ORIGIN links (no host; the query is kept exactly) in the web app AND the phone app (the app's page is `https://0.0.0.1/`; its WebView serves them, see "Photo screens in the app"). A link that names another host, `//host`, a backslash after the first `/`, no leading `/`, or is empty is dropped (a dropped `Original` is `""`, which `ViewerState.VideoUrl` / `DownloadUrl` treat as no link). `FileLinks.Default` is used by `TimelineClient` and `TrashClient` (optional last argument `FileLinks? fileLinks = null`)
- `UI/Timeline/TimelineClient.cs` — `timeline/buckets` and `assets?month=&cursor=` as `ApiOutcome` (shared sender: `ApiOutcome.SendAsync` in `UI/Setup/ApiOutcome.cs`)
- `UI/Timeline/TimelineState.cs` + `MonthState.cs` — plain C# rules: months from the buckets, only months NEAR the screen load (one page at a time), far months are dropped above 2,000 items, errors + retry. `AssetCells.KindOf` = thumbnail / video / grey cell
- `UI/Timeline/GridLayout.cs` — square cells: columns from the grid width, heights of a month from its count (no photo needed)
- Tests: `tests/PhotoLibrary.UI.Tests/Timeline/` (`FileLinksTests.cs` too); pretend library `FakeTimeline.cs` (used through `FakeServer.Timeline`). `tests/PhotoLibrary.UI.Tests/Styles/SharedStylesTests.cs` reads the two `index.html` and the three style sheets as text (helper `RepoFiles.cs`): both apps link the shared sheet first, no copy of the grid / viewer / dialog / trash rules in an app sheet, CSS gap and header height = `GridLayout`
- Details and decisions: `docs/tasks/2.4-timeline-grid.md`

### Photo viewer (task 2.5, done)
- `UI/Viewer/ViewerState.cs` — plain C# rules: open, next/previous over pages and months, what to show (small thumbnail then preview, video original, download link), preload list, close. Uses `TimelineState.Pin/Unpin/TryFind/LoadUntilAsync` (the viewer's month is never thrown away; grid and viewer share one page lock)
- Screen: `UI/Components/Viewer/PhotoViewer.razor` — black layer on top of the grid, shown by `TimelineGrid` while `ViewerState.IsOpen` (the grid stays underneath, so it keeps its scroll place). Browser side: `UI/wwwroot/js/viewer.js` (keys, swipe, focus trap, wheel lock, preloading, "failed" mark on a broken picture or video). Styles: "Photo viewer" in `UI/wwwroot/css/photolibrary.css`
- Opening: cells have `data-asset` (the id), `tabindex`, `role=button`, a label (`AssetCells.LabelFor`); ONE click/Enter/Space listener on the grid in `timeline.js` calls `TimelineGrid.OnOpen`. Closing: `TimelineGrid` notes the last photo, and `timeline.js` `reveal(id)` focuses its cell and scrolls only if the cell is not fully on the screen
- Back button: opening adds `#viewer` to the address (`TimelineGrid.OnOpen` → `NavigationManager`); `LocationChanged` with `#viewer` gone closes the viewer. Close button and Esc call `RequestCloseAsync` → `timeline.js` `goBack()` (`history.back()`), so no leftover entry. Forward onto `#viewer` (viewer closed) and a page loaded with `#viewer` replace the address by the clean one
- Visual check `2.5` (`Checks/ViewerCheck.cs`, needs login, dev server running): desktop 1280x800 and phone 390x844 (touch), each in a fresh browser, compared with `DevApi` (every month, in grid order): open (small thumbnail, preview loaded, no original of a photo asked for), Next/Previous over the whole library both ways (keys or CDP touch swipes on every second step, buttons on the others; first/last item have no Previous/Next), Download (file name + size), video (length, plays, jumps, 206, arrows on the video do not change the item), close by button / Esc / Back (same `scrollY`, focus on the cell, no `#viewer`), Forward after Back, close on a far photo (grid scrolls to it), no scrolling behind the viewer. The swipe helper rests the finger and waits before the next tap (a fling makes Chrome swallow the next tap)
- Swipe on videos (task 2.7a): `viewer.js` swipes on the picture of a `<video>`, but not when the finger goes down in the bottom `VIDEO_CONTROLS_PX` (64 px) of the video (its control bar) and not in fullscreen. Check 2.5 has the steps (`ViewerCheck.VideoSwipesAsync`). Chrome on a phone does not play/pause on a tap on the picture (a mouse click does): not caused by us. Plan and later steps: `docs/tasks/2.7-video-improvements.md`
- `viewer.js` sets `history.scrollRestoration = 'manual'` while the viewer is open: otherwise, after Back, the browser can put the page back to its saved scroll position AFTER the grid scrolled to the last photo shown
- Details and decisions: `docs/tasks/2.5-photo-viewer.md`

### Connect to a server (task 3.2a rules + 3.2b screens done; 3.2c phone check is next)
- All in `UI/Connect/`, plain C#, no MAUI (tested in `tests/PhotoLibrary.UI.Tests/Connect/`; helpers `ConnectTestApp.cs`: `MemoryServerStore`, `FakeResolver`, `RecordingHandler`). Plan and decisions: `docs/tasks/3.2-connect-and-login.md`
- `ServerAddress.cs` — typed text → clean `Uri` (`http://` and port `DefaultPort` 5080 added; the same number as the server's `appsettings.json`, a test checks it) or the "not a server address" message
- `HomeNetwork.cs` — "plain http only on the home network" (`IsHomeAddress`, `CheckAsync`; names are looked up through `IHostResolver`, whose real DNS version belongs in the Mobile project because `Dns` is not allowed in browser code). 100.64.0.0/10 is NOT home (CGNAT)
- `ServerHandlers.cs` — `ServerAddressHandler` (puts the chosen server's address in front of short paths; client `BaseAddress` = `PlaceholderBase`; refuses any other host, because the token is added to everything), `HomeNetworkOnlyHandler` (stops plain http to the internet before sending, and refuses a 3xx redirect answer), `ServerIdentityHandler` (asks `ServerTrust` first), `NetworkFailureHandler` (any non-Http network exception, for example Android's Java IOException, becomes `HttpRequestException`), `ServerHandlers.Create(connection, home, trust, network)` builds the chain: address → home network → identity → network. The handler that really sends must have `AllowAutoRedirect = false`
- `ServerConnection.cs` — the chosen server (`SavedServer`: address, `ServerId`, name) + `IServerStore` (phone: Preferences)
- `ServerConnector.cs` — `server/info` with a 5 s limit (`TimeProvider`, so tests do not wait) → `ConnectResult` (`ConnectProblem` + the message in `ConnectTexts`); sends no token; answer over 64 KB = "not a PhotoLibrary server"
- `ServerSwitcher.cs` — same `ServerId` at a new address keeps the login; another server asks first (`NeedsLogoutFirst`), then `SwitchAsync` tells the old server only if it still answers with its own id, else deletes the tokens on the phone only (`AuthSession.ForgetLocallyAsync`)
- `AppStart.cs` — first screen: no server → Connect, server without login → Login, logged in → asks the server who it is (no token): same id → Home; no answer → Home still logged in (`ServerReachable` false); anything else → Connect with a notice
- `ServerTrust.cs` — "who are you?" before ANY request leaves the app: asks `server/info` (no token) and compares the `ServerId` with the saved one (Verified / CannotReach / DifferentServer). The yes is kept until `Reset()` (network change, window Resumed, failed request, new address, app start). Different server: nothing is sent, `DifferentServerException`, event `DifferentServerFound`. One shared question, generation counter, max 3 tries. The test fake is `FakeServer` (`ServerId`, `Log`, `InfoCalls`)- Mobile side (3.2b): `Connect/` (`DnsHostResolver`, `PreferencesServerStore`, `AppNetwork` = the handler that really sends, `ConnectNotice`), `Auth/SecureTokenStore` (tokens in Android Keystore via `SecureStorage`), `MauiProgram.cs` registers it all (singletons), `App.xaml.cs` calls `ServerTrust.Reset()` on network change and window Resumed, `Components/AppGate.razor` (first screen), pages `Connect.razor`, `Login.razor`, `Home.razor` (placeholder logged-in page with Log out / Change server), `Platforms/Android/Resources/xml/network_security_config.xml`. Tests: `tests/PhotoLibrary.Mobile.Tests/ConnectSettingsTests.cs`

### Mobile app (Phase 3, task 3.1 done)
- Plan and decisions: `docs/tasks/3.0-phase-3-overview.md`, `docs/tasks/3.1-app-project.md`
- `src/PhotoLibrary.Mobile/PhotoLibrary.Mobile.csproj` — ONE target `net10.0-android` (replaces the `net10.0` of `Directory.Build.props`); `ApplicationId` `com.suhel.photos` (NEVER change), lowest Android 29, version 0.1 / 1; references `PhotoLibrary.UI`. The MAUI packages are versioned `$(MauiVersion)` in `Directory.Packages.props` (they follow the installed workload)
- Start-up: `MauiProgram.cs` (`AddMauiBlazorWebView`; `AddBlazorWebViewDeveloperTools` only inside `#if DEBUG`, so Chrome / the phone check can inspect the page), `App.xaml(.cs)`, `MainPage.xaml(.cs)` (the one `BlazorWebView`, root component `Components/Routes.razor`)
- Pages: `Components/Pages/` `Connect.razor`, `Login.razor`, `Settings.razor` (was `Home.razor`), `Photos.razor`, `Trash.razor`, `NotFound.razor` (see "Connect to a server" above and "Photo screens in the app"); `Components/Layout/MainLayout.razor` (narrow: Connect, Login), `TabsLayout.razor` (full width + `BottomBar`); web assets `wwwroot/index.html` (has `viewport-fit=cover` and the `status-bar-safe-area` element: the page starts below the status bar) and `wwwroot/app.css` (only what is special to the phone: connect / login / home screens, `.note-box`, the safe area; the colours and the grid / viewer / trash / dialog styles are in `PhotoLibrary.UI/wwwroot/css/photolibrary.css`, linked first in `index.html`)
- Android: `Platforms/Android/AndroidManifest.xml` (`INTERNET`, `ACCESS_NETWORK_STATE`, `allowBackup="false"`), `MainActivity.cs` (fixed name `com.suhel.photos.MainActivity`, so `adb shell am start -n com.suhel.photos/.MainActivity` works), `MainApplication.cs`
- Tests: `tests/PhotoLibrary.Mobile.Tests/AppSettingsTests.cs` reads the project files as text (no MAUI, no phone): package id, lowest Android version, Android-only, cloud backup off, fixed start name, debugging only in Debug builds, shared UI referenced. Helper `MobileProjectFiles.cs`
- Run on the phone: see "Commands" in CLAUDE.md
- Phone check `3.1` (`Checks/PhoneAppCheck.cs`, no login; needs the phone connected and unlocked, `ANDROID_HOME`): helpers in `tools/PhotoLibrary.VisualChecks/Phone/`: `Adb.cs` (finds adb in `%ANDROID_HOME%platform-tools`, picks the ONE phone and says what is wrong if none / two / unauthorized / offline, runs adb with an argument list, screenshots with `exec-out screencap`), `PhoneApp.cs` (install with `dotnet build -t:Install`, `ClearSavedSettingsAsync` = `run-as` delete of `shared_prefs` for a first start, start with `am start -n com.suhel.photos/.MainActivity`, stop, process id, `PackageInfo` from `dumpsys package`), `PhoneWebView.cs` (forwards `webview_devtools_remote_<pid>` to a free port, `ConnectOverCDPAsync` with Playwright (it works for the WebView; no plain-CDP fallback was needed), finds the page `https://0.0.0.1/`, real taps: element position x pixel ratio + WebView place, removes the forward at the end), `PhoneScreen.cs` (reads the status bar height, lock state and WebView place from adb text; `TapPoint`). `CheckRun` got `BrowserType`, `Watch(page)` and `SaveFileAsync` for it. Tests: `tests/PhotoLibrary.VisualChecks.Tests/PhoneTests.cs` (made-up adb answers, no phone)
- Phone check `3.2` (`Checks/PhoneConnectCheck.cs`, no dev server needed; needs the phone connected and unlocked, `ANDROID_HOME`, the dev login in env): never opens `.devdata`: server A (`CopyServer` on a new empty folder from `StorageCopy.CreateEmpty`, prefix `3.2-`, set up with the dev user as admin by `SetUpAsync`), an empty server B named "Other PC" (the same way, its own account; another ServerId), a `TempServer` in setup mode and `HtmlTestServer.cs` (a tiny page that is not a PhotoLibrary server). `adb reverse` links (phone port to PC port) are made and removed by `PhoneApp.ReverseAsync` / `RemoveReverseAsync`. `Phone/PhoneInput.cs` holds the pure helpers (tested without a phone): `EscapeText` for `adb shell input text`, reverse-link arguments, `FocusedPackage` (finds a window of another app in front, e.g. Samsung Pass), `KeyboardShown`, `IsDeploymentFile`, `FindSecrets` (token, token names, password in the app's saved files). `PhoneApp` also has `TypeTextAsync`, `PressKeysAsync`, `ReadAppFilesAsync` (`run-as` + `cat`, skips the Debug fast-deployment files) and the keep-screen-on setting. The check is one `FlowAsync` (steps 2-11 in `docs/tasks/3.2-connect-and-login.md`); a `World` object holds everything it started and `CleanUpAsync` always puts the phone and the PC back. Helpers of `PhoneAppCheck` it reuses are `internal static`.

### Web app (UI)
- `Server/WebApp/WebAppSetup.cs` — serves the WASM files; fallback to index.html for non-API paths
- Pages: `Web/Pages/` (Home = photo grid, TrashPage, Login, SetupPage, NotFound); layouts: `Web/Layout/`
- Shared components: `UI/Components/` (LoginForm, TopBar — server name + Photos/Trash links, ConfirmDialog); styles: shared ones (colours, grid, viewer, dialog, trash) in `UI/wwwroot/css/photolibrary.css` (both apps link it BEFORE their own css), the rest in `Web/wwwroot/css/app.css`
- A method that JavaScript calls (`[JSInvokable]`) does NOT draw the component again by itself (a button click does): call `StateHasChanged()` when it changed something the page shows
- A page draws again INSIDE the event of a state class (`TimelineState.Changed` → grid → viewer), at once, not later. So a state class must be consistent (indexes, current item) BEFORE it changes something that raises `Changed`, not after. `ViewerState.RemoveFromGrid` fixes its index before `timeline.Remove` for this reason (a bug that only a browser run showed first)

## Conventions
- New endpoint: `Server/Api/<Area>Endpoints.cs` with a static `Map(group)`, wired in `ApiRoutes.MapPhotoLibraryApi`; service in `Server/<Area>/`, registered in `AddPhotoLibraryApi` or a `<Area>Setup.cs`
- New DTO: `Contracts/<Area>/`
- Pure logic (no ASP.NET/EF): `Core/<Area>/`
- New entity: `Data/Entities/` + DbSet in `PhotoLibraryDbContext`; then a migration (see Commands)
- Shared Razor component: `UI/Components/`; page: `Web/Pages/`
- Tests mirror the source folder: `tests/PhotoLibrary.<Project>.Tests/<Area>/<Thing>Tests.cs`
- Visual check per task (wizard checks that need an empty server use `TempServer`; a check on a Release build uses `PublishedServer`): `tools/PhotoLibrary.VisualChecks/Checks/<Name>Check.cs` (implements `IVisualCheck`, listed in `CheckList.cs`)
- Task notes for multi-step work: `docs/tasks/<phase.task>-<name>.md`

## Commands
- Build: `dotnet build` — Test: `dotnet test`
- Run: `dotnet run --project src/PhotoLibrary.Server` (port 5080)
- Migration: `dotnet ef migrations add <Name> --project src/PhotoLibrary.Data` (the design-time factory lives in Data, so no startup project is needed)
- Visual check: `dotnet run --project tools/PhotoLibrary.VisualChecks -- --server http://localhost:5080 --check <task>`

## Gotchas
- Two server modes: endpoints/services differ in setup mode; check `ServerHost.cs` before assuming a service exists
- Registration order in `ServerHost.cs` matters (storage → database → settings → auth → api → uploads → startup check → trash → thumbnails)
- Test servers run the trash purge (its first pass at start, then on the fake clock): moving `Clock` forward 30+ days deletes trashed items forever
- Test helper `ApiTestServer.SetupAsync(serverName:, maxStorageGb:)` sends the wizard's choices; `Settings/SetupChoicesTests.cs`, `Networking/PhoneAddressEndpointTests.cs`
- `AddValidation()` must be called only once (source generator)
- Tests run the real `Program.cs`; `RestartInProcess=false` in tests. Server tests use `TestServerFactory.cs` (env "Testing", temp config file) — never touch the real `%ProgramData%` config (`RealConfigFileGuard.cs`)
- Auth helpers for tests: `tests/PhotoLibrary.Server.Tests/Auth/ApiTestServer.cs`; tus client: `Uploads/TusTestClient.cs`; setup mode: `Setup/SetupModeServer.cs`
- `/api/v1/files` is anonymous on purpose: signed links are the proof
- Blazor builds a page AGAIN when the login state changes (e.g. the wizard logs in at its last step): a page that loads data in `OnInitializedAsync` runs twice. `SetupWizard.LoadAsync` guards this (`_accountCreated`)
- `UI` must not reference `Core` (it holds the image library): `UI/Setup/ByteFormat.cs` repeats the size formatting of `Core/Storage/StorageFolderCheck.cs`
- `.devdata/` is the dev storage root (git-ignored). Only the dev server opens it; checks that start their own server work on a temp copy (`<parent>\2.4-<id>` for check 2.4, `2.6-<id>` for check 2.6, `2.7-<id>` for check 2.7, `3.2-<id>` for check 3.2; deleted at the end, leftovers of all kinds deleted at the next run). **Where the temp copies go:** `StorageCopy.DefaultParent` = a folder `PhotoLibrary.VisualChecks` NEXT TO the repository (here `D:\Workspace\PhotoLibrary.VisualChecks`), not `%TEMP%` on C: (the copy is 4.7 GB; C: was nearly full, and a copy there plus Windows Defender is the suspected cause of the single slow frames in check 2.4). The environment variable `PL_VISUALCHECKS_FOLDER` chooses another folder (the last folder is always named `PhotoLibrary.VisualChecks`: only such a folder is ever cleaned). Only check 2.3's tiny wizard server still uses `%TEMP%`. A check that deletes things (2.6) must NEVER run on `.devdata` itself
- Skip `src/PhotoLibrary.Data/Migrations/` contents (generated)
- Building `src/PhotoLibrary.Mobile` (also part of a plain `dotnet build`) takes about 3 minutes the first time and needs the `maui-android` workload + `ANDROID_HOME` / `JAVA_HOME`; `dotnet test` does not build it. The Android resource tool (aapt2) fails when the project folder path is very long (it failed at about 107 characters before `src\`; 83 is fine)

### Photo screens in the app (task 3.3b; plan and findings: `docs/tasks/3.3-photos-in-the-app.md`)
- Why files go through the app: Android's WebView blocks pictures and video from `http://` in the `https://0.0.0.1/` page, with every MixedContentMode. So the page asks for app-origin links and the app answers them (`BlazorWebView.WebResourceRequested`). No MixedContentMode is set anywhere (a test checks it)
- `UI/Connect/FileRequestRules.cs` — decides for one WebView request: `LeaveToApp` (not `https://0.0.0.1`, or not under `/api`), `ServeFile` (GET `/api/v1/files/<32 hex>/(small|preview|original)`, no user info, no fragment) or `Refuse` (anything else under `/api`, HEAD too). `PathAndQueryForServer`
- `UI/Connect/FileProxy.cs` — fetches the file from the server through the guarded chain (home network + server identity, NO token: the signed link is the proof). Sends only `Range`. Gives status, a few safe headers and a body stream; different server = 403, network failure = 502. 200/206 with a known size → `FileBodyStream`
- `UI/Connect/FileBodyStream.cs` — seekable read-only stream over the answer. The WebView skips the start of a range itself (Chromium treats the stream as the whole file); a forward jump re-requests `bytes=<from>-` instead of reading and throwing the bytes away. Reads never go past the end of the answer. Never holds a whole file
- `UI/Connect/LoginWatch.cs` — `ShouldGoToLogin(path, loggedIn)`: a login that ends while the app is open sends the person to Login (not from Login / Connect)
- `Mobile/Connect/AppFileRequests.cs` — the `WebResourceRequested` handler (rules → proxy → `WebResourceResponse` built on `e.PlatformArgs.Response`; `SetResponse` gives wrong lengths). `Mobile/Connect/FileInputStream.cs` — Java `InputStream` over `FileBodyStream` (Skip = Seek, Available; every error is thrown as Java `IOException`: a .NET exception in the WebView's native code kills the app); wrapped in `InputStreamInvoker`. `MainPage.xaml.cs` hooks the event; `MauiProgram.cs`: `NewPageClient` (token handler + chain) for `ApiClient`, `TimelineClient`, `TrashClient`; `NewClient` (chain only) for `FileProxy`
- Screens: `Components/Layout/TabsLayout.razor` (guard: no server → Connect, no login → Login; then the page + `BottomBar`), `BottomBar.razor` (Photos / Trash / Settings, `NavigateTo(..., replace: true)`; no Backup tab before 3.8), `Pages/Photos.razor` (`<TimelineGrid HideVideoFullscreen="true" />`: the WebView has no video fullscreen; real fullscreen is a Phase 5 idea), `Pages/Trash.razor`, `Pages/Settings.razor` (old Home page; test ids still start with `home-`). `AppGate.razor` listens to `Session.LoginStateChanged`
- Styles: `wwwroot/app.css` has the bottom bar and `--month-header-inset: 12px` (the shared `.month-header` uses `var(--month-header-inset, 0px)`); the shared viewer bar uses `env(safe-area-inset-top)`
- Tests: `tests/PhotoLibrary.Mobile.Tests/PhotoScreensTests.cs` (app files read as text); `tests/PhotoLibrary.UI.Tests/Connect/` `FileRequestRulesTests`, `FileProxyTests`, `FileBodyStreamTests`, `LoginWatchTests`; `Timeline/FileLinksTests`

### Back button and Download in the app (task 3.3c)
- Back: Android's `OnBackPressedDispatcher` asks the newest enabled callback first. MAUI's own callback (viewer's `#viewer` history entry, leaving the app) stays. Ours (`Mobile/Platforms/Android/AppBackCallback.cs`, created in `MainActivity.OnCreate`, detached in `OnDestroy`) is enabled ONLY while `BackController.Current != LeaveToSystem`, and re-registers itself when it turns on so it sits above MAUI's. When Back is no longer ours it disables itself and passes Back on
- `UI/Connect/BackButtonRules.cs` — pure rules: `Decide(BackSituation)` → `CancelQuestion` (a question dialog is open), `GoToPhotos` (Trash, Settings), `GoToSettings` / `GoToLogin` (Connect opened from there), else `LeaveToSystem`
- `UI/Connect/BackController.cs` — singleton: current page (`PageChanged`), open questions (`QuestionOpened` returns an `IDisposable`), where Connect was opened from (`ConnectIsOpenedFrom`), `HandleBackAsync()`, `Navigate` callback, event `Changed`. `ConfirmDialog` registers itself when a `BackController` exists (not in the web app)
- `Mobile/Components/BackWatch.razor` (first in `Routes.razor`) — tells the controller about every page change and gives it `NavigateTo(page, replace: true)`. RULE: every `NavigateTo` in the app uses `replace: true`, so the only extra history entry is the viewer's `#viewer` (a test checks it)
- Download: `UI/Connect/FileDownloader.cs` repeats the guards because DownloadManager loads the link itself, outside the handler chain: link rules (`FileRequestRules`), home network, a FRESH "who are you?" question every time (`ServerTrust.Reset()` then `VerifyAsync`), then `IDownloadStarter.Start(uri, cleanName)`. `UI/Connect/DownloadFileName.cs` — `Clean` (last path part, no control or direction characters, no `: * ? " < > |`, no dots/spaces at the ends, max 120 characters keeping the extension, empty → `photo`). `Mobile/Connect/AndroidDownloadStarter.cs` — `DownloadManager.Request`, destination `Downloads` (public dir, no storage permission on Android 10+), notification when done
- `PhotoViewer` has the parameter `OnDownload` (`TimelineGrid` passes it on). `null` (web app) → normal `<a download>` link; set (app) → `viewer-download` BUTTON + message `viewer-download-message`
- Tests: `tests/PhotoLibrary.UI.Tests/Connect/BackButtonTests.cs`, `DownloadTests.cs`; `tests/PhotoLibrary.Mobile.Tests/BackAndDownloadTests.cs` (app files read as text)
