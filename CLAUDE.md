# PhotoLibrary: self-hosted photo backup (a private Google Photos)

## What this project is
- Back up photos and videos from Android phones to a computer at home, and browse them on the web and the phone.
- ASP.NET Core server + Blazor WebAssembly web app + .NET MAUI Blazor Hybrid Android app.
- Anyone must be able to install it on their own machine (Windows, Linux, Docker, Raspberry Pi).
- The full plan is in `docs/plan.md`. Before a task, read only the sections you need (Storage design, Data model, API and backup flow, Security, Solution structure, Roadmap).

## Current phase
Phase 3: Android app (.NET MAUI Blazor Hybrid, `src/PhotoLibrary.Mobile`). Do not build anything from a later phase unless I ask.
(Update this line when a phase gate passes.)

## Navigation
Before searching the codebase, read docs/codebase-map.md.
Open only the files it points to. Grep the repo only if the map has no answer.
If you change the project structure, update the map.

## Tech
- .NET 10 (LTS), C#, nullable reference types on, file-scoped namespaces
- SQLite via EF Core, WAL mode; migrations live in PhotoLibrary.Data
- Magick.NET (thumbnails, HEIC), MetadataExtractor (EXIF), tusdotnet (resumable uploads), Serilog (logs), xUnit (tests)

## Solution layout
- src/PhotoLibrary.Server: host, REST API under /api/v1, tus uploads, serves the web app, runs as a Windows Service or systemd unit
- src/PhotoLibrary.Core: business logic (ingest, hashing, EXIF, thumbnails, storage paths, quotas). No ASP.NET Core or EF Core references here
- src/PhotoLibrary.Data: EF Core DbContext, entities, migrations
- src/PhotoLibrary.Contracts: DTOs shared by server, web and mobile
- src/PhotoLibrary.UI: Razor Class Library with shared components
- src/PhotoLibrary.Web: Blazor WebAssembly client
- src/PhotoLibrary.Mobile: .NET MAUI Blazor Hybrid, Android only (Phase 3). `dotnet build` of the whole solution needs the `maui-android` workload, the Android SDK and a JDK (`ANDROID_HOME`, `JAVA_HOME`)
- tests/: xUnit projects; server tests use WebApplicationFactory and a temp storage root

## Commands
- Build: `dotnet build`
- Test: `dotnet test`
- Run the server: `dotnet run --project src/PhotoLibrary.Server`
- Run the app on the phone (USB cable, USB debugging on, phone unlocked): `dotnet build src/PhotoLibrary.Mobile -t:Run` builds, installs and starts it. `-t:Install` installs only. Never install a Debug build with `adb install`: it uses fast deployment, so the `.apk` alone is not a working app. `adb` is in `%ANDROID_HOME%\platform-tools` (not on the PATH). Build from a folder that is not much deeper than `D:\Workspace\PhotoLibraryDev\.claude\worktrees\<name>` (the Android resource tool fails on very long paths)
- Release build on the phone (for the smoothness test): `dotnet build src/PhotoLibrary.Mobile -c Release -t:Install` (about 3 minutes). A Release APK is signed differently from the Debug one: run `adb uninstall com.suhel.photos` before going back to the Debug build (the checks keep using Debug)
- Visual check (server running, login in PL_DEV_USER / PL_DEV_PASSWORD): `dotnet run --project tools/PhotoLibrary.VisualChecks -- --server http://localhost:5080 --check <task>`. Screenshots go to Pictures\PhotoLibrary-visual-checks\<task>. Add each task's check in tools/PhotoLibrary.VisualChecks/Checks
- Visual check of the setup wizard (`--check 2.3`) needs no login and no running server: it starts and stops its own temporary empty server (`TempServer`) on the port of `--server`, so run `dotnet build` first and keep that port free (use `--server http://localhost:5091`). It uses its own temp config file and never touches the real `%ProgramData%\PhotoLibrary\config.json`
- Visual check of the photo grid (`--check 2.4`, dev server running on 5080): besides the dev library it also runs a big made-up library (120 months x 800 items) on the dev server AND on a Release build: it runs `dotnet publish -c Release` (about 30 s) and starts a second server on a free port, on a temporary copy of `.devdata` that is deleted at the end. It prints the scroll timing for Debug and judges Release (at least 55 frames/s, no frame over 100 ms)
- Visual check of the photo viewer (`--check 2.5`, dev server running on 5080, login in PL_DEV_USER / PL_DEV_PASSWORD): desktop (mouse, keys) and phone (real touch swipes) on the dev library. Opens a photo, walks Next and Previous through every item over all months (keys or swipes, and buttons), Download (real file name and size), a video (plays, jumps, Range 206), closing with the button, Esc and Back (same scroll position, focus back on the cell), Forward after Back, the page behind does not scroll, no console errors
- Visual check of the video posters (`--check 2.7`, dev server running on 5080 only for the login, login in PL_DEV_USER / PL_DEV_PASSWORD, `ffmpeg` and `ffprobe` on the PATH; run `dotnet build` first): it never touches `.devdata`. It makes ONE temporary copy (`StorageCopy`, prefix `2.7-`) and runs two copy servers on it, one after the other (`CopyServer`, free ports, this computer only). Step 0: every video of the copy is set to Pending. Part A, `--FfmpegPath` pointing at an empty folder: the log says "FFmpeg not found" with that path, nothing is tried, the report and the grid show only Pending videos (grey cells); it uploads 3 made-up clips (0.5 s, 3 s portrait with the turn flag, a broken one) and moves one video to the trash. Part B, FFmpeg from the PATH: all videos get posters (the broken clip fails with a reason, the trashed one stays Pending), every poster link is 200 WebP, small enough and upright like `ffprobe` says; grid, viewer (poster before Play, swipe on the phone), Trash page and Restore at desktop and phone size. It lists the files of `.devdata/library` and `.devdata/thumbs` before and after: they must be the same. Takes about 2 minutes and copies the whole dev library (several GB) to the check folder (next to the repo, on D:)
- Visual check of the Android app on the phone (`--check 3.1`, no login, no server needed; `--server` is still required, any address): the phone is connected by USB, USB debugging on, screen on and unlocked (it wakes the screen but cannot type a PIN), `ANDROID_HOME` set, only ONE phone or emulator connected. It installs the Debug app (`dotnet build src/PhotoLibrary.Mobile -t:Install`), stops it, deletes its saved settings (`run-as` on the Debug app: the server address and login; never `pm clear`) and starts it fresh, and drives its page from the PC: adb forwards the WebView debug socket to a free port, Playwright connects to it, and every tap is a REAL finger tap (`adb shell input tap`). It checks the install (version 0.1, lowest Android 10, target 36), the page (a first start shows the Connect screen; the phone's real Android version; title below the status bar), the address box and Connect button, no console errors and no Blazor error bar. (Connect, login and the shared dialog are checked by check 3.2.) Takes about 1 minute; the app stays installed. Screenshots (page + whole screen) go to `Pictures\PhotoLibrary-visual-checks\3.1`
- Visual check of connect and login on the phone (`--check 3.2`, login in PL_DEV_USER / PL_DEV_PASSWORD, used only to set up its own small server; the dev server does NOT need to run; `--server` is still required, any address; run `dotnet build` first): the phone is connected by USB, USB debugging on, screen on and unlocked (it fails fast when locked; it keeps the screen on while plugged in and puts the setting back at the end), `ANDROID_HOME` set, only ONE phone. It never opens or copies `.devdata`: it starts server A (a small NEW library with no photos, the dev user as admin, temp folder prefix `3.2-`), an empty second server B ("Other PC", a different ServerId), an empty setup-mode server and a tiny HTML page server, and links them to the phone with `adb reverse` (phone `127.0.0.1:<port>` to a PC port; all links removed at the end). Taps are real finger taps; the user name and addresses are typed with the phone keyboard, the password only through the page. It checks: the wrong-address messages, connect, a wrong and the right password (it closes the phone's Samsung Pass "Save password?" sheet with Back), no token or password in the app's saved files (`run-as`, Debug build), restart keeps the login, same server at a new address, a stranger at the saved address at app start and after the server was off (the stranger gets only `server/info`, no token), the "Connect to a different server?" question (Cancel, then "Log out and connect"; the old server is told about the logout), log out. At the end the phone is clean (saved settings deleted, app on the Connect screen, no reverse links) and the temp folders are deleted. Takes about 3.5 minutes (most of it is the app build and install). Screenshots (page + whole screen) go to `Pictures\PhotoLibrary-visual-checks\3.2`
- Visual check of the trash (`--check 2.6`, dev server running on 5080 only for the login, login in PL_DEV_USER / PL_DEV_PASSWORD; run `dotnet build` first): it deletes things, so it never touches `.devdata`. Desktop and phone each run on their own fresh temporary COPY of `.devdata` (`StorageCopy`, database copied with the SQLite backup API) with their own server on a free port (`CopyServer`, `--AssetPageSize 5`; it refuses to start outside the check folder `PhotoLibrary.VisualChecks` (see "Where the temp copies go" in docs/codebase-map.md)); copy, server and port are cleaned up at the end. It checks: removal after 30 days and a power cut before the start, Delete in the viewer (photo, a playing video, the only item of a month, the oldest item), the Trash page, Show more, Restore, Delete forever, Empty trash, the colours of the two question buttons. It lists the files of `.devdata/library` and `.devdata/thumbs` before and after: they must be the same.

## Rules (always follow)
- Never hard-code paths, ports or limits. Read them from config: StorageRoot, Port, MaxStorageGb, MinFreeSpaceGb.
- The app writes only inside StorageRoot, plus its own config file.
- Never modify, re-encode or strip metadata from original photos.
- The server builds every file path itself. Never use a client file name to choose a folder.
- Every asset endpoint checks that the asset belongs to the logged-in user.
- Use async code and pass CancellationToken through.
- Testing: I am new to testing and have never written a test. You write all tests yourself (xUnit), keep them simple and readable, and name them in plain words (e.g. `SamePhoto_IsDetectedAsDuplicate`). Add tests with every change, run `dotnet test`, and fix failures before saying a task is done. When you add tests, list them in one line each, in simple English, so I know what is checked.
- Keep changes small: one task at a time, then stop so I can review and commit.
- After each task, explain what you changed and why in simple English (B1 level). I want to understand the code, not only have it.
- Visual checks: for any task that changes what can be seen in a browser, after `dotnet test` passes, start the server and check it in the built-in Browser pane (or Claude in Chrome when running in a terminal): open the pages, click through the main flow, read the console for errors, and take screenshots. Tell me what you saw. If the Browser pane and Claude in Chrome are not available, use Playwright (headless Chromium) with screenshots instead. Don't stop.

## Decisions
- App name: not decided (PhotoLibrary is a placeholder)
- License: not decided
- Default port: 5080 for now
- Phase 1 gate passed on 2026-12-05 with 652 files instead of 1,000 (629 photos incl. 43 HEIC all Ready, 23 videos Pending, 0 duplicates, second run uploaded 0). I decided this is enough.
- Phase 2 gate passed on 2026-12-06 on the full test library (652 items: 629 photos, 23 videos, 32 months; all 629 photo thumbnails Ready, 0 duplicates). Checks 2.2, 2.4, 2.5, 2.6 pass and `dotnet test` passes (954 tests). Release scroll timing 59 frames/s when clean, but 2 of 4 runs had 1-2 single slow frames (117 and 150 ms) while Windows Defender was busy; limits not loosened. My phone test passed (scrolling incl. July 2025, swipe, video playback, trash and restore). Details: "Phase 2 gate result" in `docs/plan.md`.
- Task 2.7 (video improvements: video posters with FFmpeg, FFmpeg stays optional, and swipe on videos) was added to Phase 2 after my phone test. It is done: my phone test passed on 2026-12-07 (pictures with a play badge in the grid, poster before Play, swipe on a paused and a playing video, the 64 px bar zone does not swipe, trash and restore). Check 2.7 passes, `dotnet test` passes (1,016 tests). **Phase 2 is done. Current phase: Phase 3.**
- HDR video posters (iPhone HLG videos look a little flat): I decided to leave them as they are. Tone-mapping is in the Phase 5 ideas.
- The visual checks put their big temporary copies of `.devdata` in `D:\Workspace\PhotoLibrary.VisualChecks` (next to the repo), not in %TEMP% on C: (C: is almost full; `PL_VISUALCHECKS_FOLDER` can choose another place). The 100 ms limit of check 2.4 stays.
- Phase 3 plan approved on 2026-12-07 (tasks 3.1 to 3.9, decisions D1 to D7 in `docs/tasks/3.0-phase-3-overview.md`): Android package id `com.suhel.photos` (never change it); lowest Android version 10; backup takes all photos and videos; no backup without the photo location permission; foreground service for the backup; photos deleted forever are not uploaded again (server keeps their fingerprints); the gate run uses a new, separate storage folder. The release signing key stays outside the repo, with a backup copy.
