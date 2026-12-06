# PhotoLibrary: self-hosted photo backup (a private Google Photos)

## What this project is
- Back up photos and videos from Android phones to a computer at home, and browse them on the web and the phone.
- ASP.NET Core server + Blazor WebAssembly web app + .NET MAUI Blazor Hybrid Android app.
- Anyone must be able to install it on their own machine (Windows, Linux, Docker, Raspberry Pi).
- The full plan is in `docs/plan.md`. Before a task, read only the sections you need (Storage design, Data model, API and backup flow, Security, Solution structure, Roadmap).

## Current phase
Phase 2: Web app. Do not build anything from a later phase unless I ask.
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
- src/PhotoLibrary.Mobile: .NET MAUI Blazor Hybrid, Android (Phase 3). Not created yet: it needs the MAUI workload and Android SDK, so it is added in Phase 3
- tests/: xUnit projects; server tests use WebApplicationFactory and a temp storage root

## Commands
- Build: `dotnet build`
- Test: `dotnet test`
- Run the server: `dotnet run --project src/PhotoLibrary.Server`
- Visual check (server running, login in PL_DEV_USER / PL_DEV_PASSWORD): `dotnet run --project tools/PhotoLibrary.VisualChecks -- --server http://localhost:5080 --check <task>`. Screenshots go to Pictures\PhotoLibrary-visual-checks\<task>. Add each task's check in tools/PhotoLibrary.VisualChecks/Checks
- Visual check of the setup wizard (`--check 2.3`) needs no login and no running server: it starts and stops its own temporary empty server (`TempServer`) on the port of `--server`, so run `dotnet build` first and keep that port free (use `--server http://localhost:5091`). It uses its own temp config file and never touches the real `%ProgramData%\PhotoLibrary\config.json`
- Visual check of the photo grid (`--check 2.4`, dev server running on 5080): besides the dev library it also runs a big made-up library (120 months x 800 items) on the dev server AND on a Release build: it runs `dotnet publish -c Release` (about 30 s) and starts a second server on a free port, on a temporary copy of `.devdata` that is deleted at the end. It prints the scroll timing for Debug and judges Release (at least 55 frames/s, no frame over 100 ms)
- Visual check of the photo viewer (`--check 2.5`, dev server running on 5080, login in PL_DEV_USER / PL_DEV_PASSWORD): desktop (mouse, keys) and phone (real touch swipes) on the dev library. Opens a photo, walks Next and Previous through every item over all months (keys or swipes, and buttons), Download (real file name and size), a video (plays, jumps, Range 206), closing with the button, Esc and Back (same scroll position, focus back on the cell), Forward after Back, the page behind does not scroll, no console errors
- Visual check of the trash (`--check 2.6`, dev server running on 5080 only for the login, login in PL_DEV_USER / PL_DEV_PASSWORD; run `dotnet build` first): it deletes things, so it never touches `.devdata`. Desktop and phone each run on their own fresh temporary COPY of `.devdata` (`StorageCopy`, database copied with the SQLite backup API) with their own server on a free port (`CopyServer`, `--AssetPageSize 5`; it refuses to start outside `%TEMP%PhotoLibrary.VisualChecks`); copy, server and port are cleaned up at the end. It checks: removal after 30 days and a power cut before the start, Delete in the viewer (photo, a playing video, the only item of a month, the oldest item), the Trash page, Show more, Restore, Delete forever, Empty trash, the colours of the two question buttons. It lists the files of `.devdata/library` and `.devdata/thumbs` before and after: they must be the same.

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
- Task 2.7 (video improvements) added to Phase 2 after my phone test: video posters with FFmpeg (moved forward from Phase 5; FFmpeg stays optional) and swipe on videos. "Current phase" stays Phase 2 until 2.7 is done and I confirm.
