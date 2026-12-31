# Developer guide (working by hand, without Claude Code)

For a developer who works in VS Code and PowerShell. Every command here is the real one for this repo. Run them from the
repo folder (`PhotoLibraryDev`, wherever you cloned it) in **PowerShell** unless a step says otherwise. Each step has "You should see"
so you know it worked.

**Rules for this guide:** it never contains passwords or keys, only the NAMES of environment variables. Your values live
in your Windows user variables or in your head. Commands marked **(changes things)** write or delete something: read the
step first.

Related files: `CLAUDE.md` (project rules), `docs/plan.md` (the full plan), `docs/codebase-map.md` (where code lives),
`docs/tasks/` (one note per bigger task).

---

## 0. Working from two PCs

There are two development PCs. One is also the family's real server; the other has no family server. **GitHub is the only
link between them.** The protection rules in `CLAUDE.md` apply on a PC where the Windows service `PhotoLibrary` exists
**or** the file `%ProgramData%\PhotoLibrary\config.json` exists. Check which PC you are on:

```powershell
sc.exe query PhotoLibrary                               # no family server: error 1060
Test-Path "$env:ProgramData\PhotoLibrary\config.json"   # no family server: False
```

Only when BOTH answers say so are you on a PC without a family server.

**The laptop's server holds only test photos (owner, 2026-12-30).** Both answers say "installed" there, but checks may install, update, restart and uninstall its service and use its library, until the owner says that real family photos are on it (CLAUDE.md, "The laptop's server"). Then the protection rules apply again at once. Check 4.1 Part B (7.3) and check 4.9 Part B (7.4) refuse next to an installation, unless the owner sets the switch `PL_CHECK_OVER_INSTALLED_SERVER` to today's date (7.3a).

- **Start every session** with `git pull --ff-only`. If it refuses, the two PCs have different commits: stop and sort that out first.
- **End every session** with commit and push. `git status` must be clean and say "up to date with 'origin/main'".
- **Per PC, never in git:** `.devdata` (each PC has its own dev library and dev accounts, 3.3 and 3.4), the release signing key
  (8.5), `.local`, the environment variables (1.2), installed tools, virtual phones (5.3), adb's key (a phone asks again for USB
  debugging on each PC) and firewall rules (1.5).
- **Emulators on the second PC (no family server):** both virtual phones have 4096 MB RAM there (`hw.ramSize` in the `config.ini` of each
  virtual phone). Run only ONE emulator at a time. All other settings are the same as on the first PC.
- **The Debug signing key must be the same on both PCs.** It is `%LOCALAPPDATA%\Xamarin\Mono for Android\debug.keystore`. .NET makes a
  different one on each PC, and a phone refuses an update signed with another key until the app is uninstalled (that deletes the app's
  data). Copy the first PC's file by USB to the same place, over any key the new PC made, BEFORE the app is installed on a phone or
  emulator from that PC. Building without installing is fine. Never put it in git.
- **Never write a drive letter or a user folder** in code, scripts or instructions: use paths relative to the repo, or the variables.
  `NoPathsOutsideTheRepoTests` fails otherwise. `docs/tasks` and `docs/plan.md` also hold records of past runs; their paths belong
  to the first PC, so do not copy them.

| Variable | Which PC needs it |
| --- | --- |
| `ANDROID_HOME`, `JAVA_HOME` | every PC (without them `dotnet build` of the whole solution fails) |
| `ANDROID_AVD_HOME` | a PC that runs emulators |
| `PL_DEV_USER`, `PL_DEV_PASSWORD` | a PC that runs checks with a login |
| `PL_ANDROID_KEYSTORE`, `PL_ANDROID_KEYSTORE_PASSWORD` | only a PC that builds releases (with the SAME key file, copied from a backup, 8.5) |
| `PL_DEV_ADMIN_USER`, `PL_ANDROID_KEY_ALIAS`, `PL_DEVICE`, `PL_VISUALCHECKS_FOLDER`, `PL_GATE_PHOTOS`, `PL_GATE_STORAGE`, `PL_ISCC` | optional, on any PC (1.2) |

---

## 1. First-time setup on a new PC

### 1.1 Tools to install

| Tool | Version in use | Why |
| --- | --- | --- |
| .NET SDK | 10 (`global.json` asks for 10.0.100 or a newer 10.0.x) | build, test, run |
| .NET workload `maui-android` | 10.0.x | builds the Android app |
| JDK | OpenJDK 17 (we use 17.0.14) | the Android build tools need Java |
| Android SDK | platform `android-36`, `build-tools;36.0.0`, `platform-tools`, `emulator`, `cmdline-tools` | build, `adb`, emulators |
| Emulator images | `system-images;android-36;google_apis;x86_64` and `system-images;android-29;google_apis;x86_64` | Android 16 and Android 10 test phones |
| FFmpeg + FFprobe | any recent | video posters, and checks 2.7 / 3.R |
| Google Chrome | normal install | the visual checks drive Chrome (`Channel = "chrome"`) |
| Git | any recent | source control |
| Windows Hypervisor Platform | Windows feature | the emulators need it (see 5.3) |
| Inno Setup | 6 (we use 6.7.3, installed per user) | builds the Windows installer (see 3.3c) |

Install the .NET parts:

```powershell
winget install Microsoft.DotNet.SDK.10
dotnet workload install maui-android
dotnet tool restore
```

(`dotnet tool restore` installs `dotnet-ef`, the database migration tool, from `dotnet-tools.json`.)
New migration: `dotnet tool run dotnet-ef migrations add <Name> --project src/PhotoLibrary.Data`. The server copies `data/library.db` to `backups/db/library-<date>.db` at every start BEFORE it migrates (newest 7 kept), and while it runs once a day to `backups/db/daily-<date>.db` (newest 7 kept, counted separately; settings `DatabaseCopyIntervalHours` and `DatabaseDailyCopiesToKeep` in `appsettings.json`; look for "Daily database copy" in the log); to go back after a bad migration, stop the server and put a copy over `data/library.db`. The test `TestData/library-0.1.0.db` is a real database of release 0.1.0 with made-up rows (it is migrated as a copy). Never change it. To make it again (only if the old schema must change, which it must not): `PL_MAKE_OLD_DB=1 dotnet test tests/PhotoLibrary.Server.Tests --filter OldDatabaseFileMaker`.
FFmpeg: `winget install Gyan.FFmpeg` (or any build; the folder must be on the PATH).
Inno Setup (no Administrator needed): `winget install --id JRSoftware.InnoSetup --exact --scope user --accept-package-agreements --accept-source-agreements`
(it goes to `%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe`).

Keep the Android parts together in one folder of your choice, with `sdk` (SDK), `jdk` (JDK 17), `avd` (virtual phones)
and `keys` (the release key, see section 8) inside. Any folders work: only the variables below must point to
them. Install the SDK packages with the SDK manager from the command-line tools:

```powershell
& "$env:ANDROID_HOME\cmdline-tools\19.0\bin\sdkmanager.bat" --list_installed
& "$env:ANDROID_HOME\cmdline-tools\19.0\bin\sdkmanager.bat" "platforms;android-36" "build-tools;36.0.0" "platform-tools" "emulator" "system-images;android-36;google_apis;x86_64" "system-images;android-29;google_apis;x86_64"
```

> Never install the emulator packages from Git Bash with a `--sdk_root=` path that has backslashes: Bash eats the backslashes and makes a
> stray folder. Use PowerShell and quote the path.

### 1.2 Environment variables (names only)

Set them as **user** variables (Settings, System, About, Advanced system settings, Environment Variables), then open a NEW
PowerShell window.

| Name | What it holds | Needed for |
| --- | --- | --- |
| `ANDROID_HOME` | the Android SDK folder | the app build, `adb`, emulators, phone checks |
| `JAVA_HOME` | the JDK 17 folder | the app build |
| `ANDROID_AVD_HOME` | where virtual phones are stored | emulators |
| `PL_DEV_USER` | the user name of your dev MEMBER (it owns the photos of the dev library; here the old dev user `devadmin`) | visual checks that log in |
| `PL_DEV_PASSWORD` | the password of the dev member, and of the dev admin too | visual checks that log in |
| `PL_DEV_ADMIN_USER` | optional, the user name of the dev ADMIN (default `dev-server-admin`; never the same as `PL_DEV_USER`) | admin calls of the checks, the one-time conversion (3.4a) |
| `PL_ANDROID_KEYSTORE` | the full path of the release key file | signed Release build (section 8) |
| `PL_ANDROID_KEYSTORE_PASSWORD` | the key's password | signed Release build (section 8) |
| `PL_ANDROID_KEY_ALIAS` | optional, the key's alias (default `photolibrary`) | signed Release build |
| `PL_DEVICE` | optional, a default phone serial for the phone checks | phone checks |
| `PL_VISUALCHECKS_FOLDER` | optional, where the checks put their big temp copies (default `.local\PhotoLibrary.VisualChecks` in the repo); leave it unset: the project keeps everything inside the repo | checks that copy `.devdata` |
| `PL_GATE_PHOTOS` | the folder with your test photos and videos; **no default** (`3.9-seed` and `3.9-proof` stop with a message without it) | Phase 3 gate helpers |
| `PL_GATE_STORAGE` | optional, the gate server's storage folder (default `.local\gate3\storage` in the repo) | `3.9-proof` |

### 1.2a Where the project keeps its files (`.local`)

Everything this project makes lives inside the repo. Data, logs, screenshots and temp copies go to the git-ignored folder
`.local\` at the repo root (owner's rule, 2026-12-20; also in CLAUDE.md):

| Folder or file | What is in it |
| --- | --- |
| `.local\shots\<check>\` | screenshots and reports of every visual check (the default of `--out`) |
| `.local\check.lock` | the "one check at a time" lock |
| `.local\installed-server\` | only while check 4.1 Part B runs with its one-run switch (7.3a): notes about the installed server and a copy of its config file. **Never delete it by hand** |
| `.local\PhotoLibrary.VisualChecks\` | the checks' temp copies and small new libraries (`<prefix><id>`), `device-state\` of check 3.R, old gate logs |
| `.local\PhotoLibrary.VisualChecks\temp\` | the small temp servers (`2.3-`, `4.2-` ...), test pages, touch scripts, `emulator.log` |
| `.local\gate3\storage` | the default storage folder of a Phase 3 gate server (`PL_GATE_STORAGE`) |

The only places outside the repo are: the folders named by `ANDROID_HOME`, `ANDROID_AVD_HOME`, `JAVA_HOME` and `PL_ANDROID_KEYSTORE`, `%USERPROFILE%\.android`
(adb's key), `%TEMP%` for the unit tests' temp folders only, the normal .NET / NuGet / Inno Setup / Chrome install folders,
and, on the family-server PC only, the real server (its `PhotoLibraryHome` folder, `%ProgramData%\PhotoLibrary`, `%ProgramFiles%\PhotoLibrary`, the
service). The test `NoPathsOutsideTheRepoTests` fails when code in `src`, `tools` or `deploy` names any other place.

Set a normal (non-secret) path variable like this, then open a new window:

```powershell
[Environment]::SetEnvironmentVariable('ANDROID_HOME', (Read-Host 'Full path of the Android SDK folder'), 'User')
```

For the two password variables use the Windows dialog (no command line, so nothing lands in your PowerShell history).

### 1.3 How to check each one

```powershell
dotnet --version                       # 10.0.x
dotnet workload list                   # a line with maui-android
dotnet tool list                       # dotnet-ef
& "$env:JAVA_HOME\bin\java.exe" -version   # openjdk version "17..."
& "$env:ANDROID_HOME\platform-tools\adb.exe" version   # Android Debug Bridge version 1.0.41 ...
ffmpeg -version                        # ffmpeg version ...
ffprobe -version
Test-Path "$env:ProgramFiles\Google\Chrome\Application\chrome.exe"   # True
```

Check that variables are SET without showing their values:

```powershell
'ANDROID_HOME','JAVA_HOME','ANDROID_AVD_HOME','PL_DEV_USER','PL_DEV_PASSWORD','PL_ANDROID_KEYSTORE','PL_ANDROID_KEYSTORE_PASSWORD' |
  ForEach-Object { "{0,-30} set={1}" -f $_, [bool][Environment]::GetEnvironmentVariable($_) }
```

You should see `set=True` for each. Last, build everything:

```powershell
dotnet build
```

You should see `Build succeeded.` and `0 Warning(s)`, `0 Error(s)`. (Warnings are errors in this repo.) The first build
is slow (it restores packages and builds the Android app).

### 1.4 `adb` is not on the PATH

`adb.exe` is in `%ANDROID_HOME%\platform-tools`. Either call it with the full path (as this guide does) or, for this
window only:

```powershell
$adb = "$env:ANDROID_HOME\platform-tools\adb.exe"
& $adb devices
```

### 1.5 Firewall rules

The server and the phone checks need Windows Firewall to allow incoming connections on your home network. Use **Private**
networks only: never open these ports for Public networks. First make sure your Wi-Fi is set to Private (Settings,
Network and Internet, Wi-Fi, your network, Network profile: Private).

Look at the rules that exist:

```powershell
Get-NetFirewallRule -Enabled True -Direction Inbound | Where-Object { $_.DisplayName -match 'PhotoLibrary' } |
  ForEach-Object { $p = $_ | Get-NetFirewallPortFilter; "{0} | {1} | {2} | port {3}" -f $_.DisplayName, $_.Profile, $_.Action, $p.LocalPort }
```

You should see (on this PC): `PhotoLibrary (TCP 5080, home network)` (Private, Allow, port 5080) and
`PhotoLibrary check 5081` (Private, Allow, port 5081). Windows also adds rules named `PhotoLibrary.Server` and
`PhotoLibrary.VisualChecks` itself when you click "Allow access" in its pop-up.

Make the rules (open PowerShell **as Administrator**; **changes things**):

```powershell
New-NetFirewallRule -DisplayName "PhotoLibrary (TCP 5080, home network)" -Direction Inbound -Protocol TCP -LocalPort 5080 -Action Allow -Profile Private
New-NetFirewallRule -DisplayName "PhotoLibrary check 5081" -Direction Inbound -Protocol TCP -LocalPort 5081 -Action Allow -Profile Private
```

Port 5080 is the server (dev and gate). Port 5081 is used by check 3.8 Part D (real Wi-Fi off and on), and check 4.9 Part B uses both ports. Only switch the
5081 rule on when you run one of them, if you want to be strict:
`Disable-NetFirewallRule -DisplayName "PhotoLibrary check 5081"` and `Enable-NetFirewallRule ...` (as Administrator).

---

## 2. Project map

```
PhotoLibraryDev/
  CLAUDE.md                     project rules and the long list of check commands
  PhotoLibrary.slnx             the solution
  global.json                   pins the .NET SDK
  Directory.Build.props         shared settings: warnings are errors, nullable on
  Directory.Packages.props      ALL NuGet package versions, in one place
  dotnet-tools.json             local tool: dotnet-ef
  docs/                         plan.md, codebase-map.md, this guide, tasks/ (one note per task)
  src/
    PhotoLibrary.Server         the host: REST API /api/v1, tus uploads, serves the web app, background jobs
    PhotoLibrary.Core           business logic (hashing, EXIF, thumbnails, storage paths). No ASP.NET or EF references
    PhotoLibrary.Data           EF Core DbContext, entities, migrations (SQLite)
    PhotoLibrary.Contracts      DTOs shared by server, web and phone
    PhotoLibrary.UI             Razor Class Library: shared screens, grid, viewer, styles, login logic
    PhotoLibrary.Web            Blazor WebAssembly app (the browser client)
    PhotoLibrary.Mobile         the Android app (.NET MAUI Blazor Hybrid, Android only)
    PhotoLibrary.Backup         the phone's backup rules in plain C# (list, scan, fingerprints, engine). No Android code
  tests/                        xUnit projects: Core, Server, UI, Mobile, Backup, VisualChecks (tests of the check tool), DevDataConvert (tests of the conversion tool)
  tools/
    PhotoLibrary.UploadTool     command line: upload a folder of photos to a server over tus
    PhotoLibrary.DevDataConvert one-time developer tool: turns the dev user of `.devdata` into a member and makes a dev admin (3.4a); never shipped
    PhotoLibrary.VisualChecks   the visual checks (Playwright + adb): one class per task in Checks/
  .devdata/                     the dev server's storage (NOT in git)
```

Where to find code for a feature: open `docs/codebase-map.md`; it lists the files per feature.

---

## 3. The dev server

### 3.1 Start

```powershell
dotnet run --project src/PhotoLibrary.Server
```

You should see log lines ending with something like `Now listening on: http://[::]:5080` and
`Application started. Press Ctrl+C to shut down.` It runs in the **Development** environment (from `launchSettings.json`)
and keeps its data in `.devdata` (`appsettings.Development.json`: `StorageRoot` = `../../.devdata`).
The port, the storage limit and the free-space limit come from config (`Port` 5080, `MinFreeSpaceGb` 5 in
`src/PhotoLibrary.Server/appsettings.json`); never hard-code them.

Check it answers:

```powershell
Invoke-RestMethod http://localhost:5080/api/v1/server/info
```

You should see `setupDone : True`, `storageReady : True` and a `serverName`.

### 3.2 Stop

Press **Ctrl+C** in the server window. You should see `Application is shutting down...` and the prompt comes back.

**A stuck or forgotten server** (the window is gone, or the port is "in use"): find who owns port 5080 and stop it.

```powershell
Get-NetTCPConnection -LocalPort 5080 -State Listen | Select-Object LocalAddress, OwningProcess
Get-Process -Id <the OwningProcess number>          # check the name first: PhotoLibrary.Server (or dotnet)
Stop-Process -Id <the OwningProcess number>         # (changes things) a hard stop; the server recovers on the next start
```

The dev server and a server started by hand with the same port both use port 5080, so only one of them can run.
A running server also **locks its DLLs**: `dotnet build` then fails with "being used by another process". Stop the
server first.

### 3.3 Where the data is, and how to reset it safely

`.devdata` in the repo folder holds `library` (original photos), `thumbs`, `data` (the SQLite database),
`uploads`, `backups` and `logs` (the server log, one file per day). It is git-ignored. The checks and tests are written
so they never change it (they work on temp copies), except normal use of the dev server.

To start from an empty server, **rename, don't delete** (so you can get it back):

1. Stop the server (Ctrl+C).
2. `Rename-Item .devdata .devdata-old` **(changes things)**
3. Start the server. With no data it starts in **setup mode**: open `http://localhost:5080` and the setup wizard asks for
   the storage folder, your admin account, a server name and a limit. This account is the dev ADMIN: use `PL_DEV_ADMIN_USER` (default `dev-server-admin`) and `PL_DEV_PASSWORD`.
   Then make the dev MEMBER with an invite (3.4), with `PL_DEV_USER` and the same password, so the visual checks can log in.
4. Happy with it? Delete `.devdata-old` later. Not happy? Stop the server, delete the new `.devdata`, rename back.

To fill a new server with photos from a folder of test photos (your own folder; the tool only reads it):

```powershell
dotnet run --project tools/PhotoLibrary.UploadTool -- --server http://localhost:5080 --user <your dev user> --folder <your test photo folder> --recursive
```

It asks for the password. Run it again any time: files the server already has are skipped.

**The dev server never reads `%ProgramData%\PhotoLibrary\config.json`** (since task 4.1a). In the Development
environment its own config file is `src/PhotoLibrary.Server/config.development.json` (git-ignored; it does not exist
unless you make it; same format as the real one). So a server installed on the same PC (task 4.1c) and the dev server do
not disturb each other. `--ConfigFile <path>` and `PHOTOLIBRARY_CONFIG_FILE` still win (the checks use them).
Servers that are NOT in the Development environment (a published server, the installed
service) read the real file unless you give them their own `--ConfigFile <path>`: never let a setup wizard write the real
file on a dev PC.

### 3.3a Running the server as a Windows service, and its start-up log

The server can run as a Windows service (task 4.1a; the installer of 4.1c sets it up, see 3.3c). Nothing changes for `dotnet run`, the
tests, Linux or Docker: it only becomes a service when the Windows service manager starts it (service name
`PhotoLibrary`). As a service:

- It runs in the program folder (not System32) and stops within `ShutdownTimeoutSeconds` (setting, default 15, 1 to 120;
  the service manager waits about 30 seconds).
- It writes a **small start-up log** to `%ProgramData%\PhotoLibrary\logs\startup-<date>.log` (7 days, 2 MB per file).
  It says how the server started (version, config file) and why it stopped, so "why does it not start?" has an answer
  even when the library disk is missing (the normal log lives inside the library folder). A fatal error is also written
  to the Windows Event Log (source `PhotoLibrary`, Application; the installer registers the source, without it only the
  log file has it). `dotnet run` and the tests never write this log.
- After the setup wizard chose the storage folder it stops with exit code 3 and the service manager must start it
  again (a Windows service cannot start a second server in the same process). The installer sets this up (task 4.1c:
  restart after 5 s on the first failure, `sc failureflag PhotoLibrary 1`).

To try it by hand you need an Administrator PowerShell and a published build; the check for it is `4.1` Part B (task 4.1d, section 7.3).


### 3.3b The self-contained Windows build (task 4.1b)

`powershell -ExecutionPolicy Bypass -File deploy\windows\publish.ps1` (about 45 seconds; the PowerShell policy of this PC
blocks scripts without `-ExecutionPolicy Bypass`) publishes the server for **win-x64, self-contained** (the .NET runtime is
inside, so the family PC needs no .NET install; not trimmed) with the web app included, into `artifacts\windows\server`
(about 190 MB, git-ignored; the folder is emptied first). The developer-only `BlazorDebugProxy` folder and
`appsettings.Development.json` are removed from it. The installer of task 4.1c packs this folder.

- **The web app is never trimmed either** (bug of release 0.2.0: every admin page was blank on the installed server).
  `src/PhotoLibrary.Web/PhotoLibrary.Web.csproj` says `<PublishTrimmed>false</PublishTrimmed>` (a Blazor WebAssembly app is
  trimmed by default in Release; the web app download is about 6.5 MB compressed instead of 3 MB). And the script first
  deletes the web app's `obj\Release` and `bin\Release`: the step that turns its `.dll` files into `.wasm` files skips a file
  whose old `.wasm` is newer than the `.dll`, and the framework `.dll` files come from NuGet with old dates. So 0.2.0 shipped
  `.wasm` files of an earlier TRIMMED publish, cut for the 0.1.0 code: `AuthorizeAttribute.Roles` had no setter, and the
  .NET runtime in the browser died on `[Authorize(Roles = "Admin")]` (`[MONO] * Assertion at ... object.c:146`).
  After publishing, the script compares every framework `.wasm` of the published web app with the untrimmed file of the
  build (`src\PhotoLibrary.Web\obj\Release\net10.0\webcil`, same size required) and stops with "The web app is TRIMMED"
  otherwise. It prints `Web app: N framework files checked, none is trimmed.`

- **The version** comes from ONE place: `<Version>` in `Directory.Build.props` (now `0.1.0`). `server/info` shows it, the
  exe's file version has it, and the installer and the release folder will read it. Raise it there only.
- **Try it by hand**, never on the real config: make a temp folder with `config.json` = `{ "StorageRoot": "", "Port": 5093 }`
  and run `PhotoLibrary.Server.exe --ConfigFile <that file> --ListenOnNetwork false`; open `http://localhost:5093`.
- **Checks on the published build:** set `PL_SERVER_EXE` to the exe (full path) before running a check. Every server the
  check starts itself (`TempServer`: checks 2.3, 4.2 and the wizard part of 3.R-web; `CopyServer`: checks 4.6, 3.R-web and
  the phone checks) then is that exe (Production environment, started from its own folder, own temp config file) instead of
  the Debug build; a wrong path stops the check. The check prints `Check servers: the PUBLISHED exe ...` at the top, so a
  report always says which build was tested. For example check 4.6 Part A on the published build:

  ```powershell
  $env:PL_SERVER_EXE = "$PWD\artifacts\windows\server\PhotoLibrary.Server.exe"; $env:PL_CHECK_46_PARTS = 'A'
  dotnet run --project tools/PhotoLibrary.VisualChecks -- --server http://localhost:5091 --check 4.6
  $env:PL_SERVER_EXE = ''; $env:PL_CHECK_46_PARTS = ''
  ```

  The release script runs exactly this (8.6, step 2b). A Release-only break is invisible to the Debug checks: 0.2.0 passed
  all of them and still crashed every admin page once published.

### 3.3c The Windows installer (task 4.1c)

`powershell -ExecutionPolicy Bypass -File deploy\windows\build-installer.ps1` builds
`artifacts\windows\PhotoLibrary-Setup-<version>.exe` (about 86 MB, git-ignored) from `artifacts\windows\server` with
`deploy\windows\PhotoLibrary.iss`. Run it after `publish.ps1`, or add `-Publish` to run both (about 2 minutes). It needs
Inno Setup 6 (section 1.1; it finds `ISCC.exe` in the per-user or the all-users folder, or use `-Iscc <path>` /
`PL_ISCC`) and no Administrator. It stops when the published exe has another version than `Directory.Build.props`.
It only builds the installer: **running it needs Administrator rights and changes this PC** (check 4.1 Part B, task 4.1d).

What the installer does:
- Files to `%ProgramFiles%\PhotoLibrary`, with our own FFmpeg in its `ffmpeg` folder (3.3g; the build stops without it). An optional page asks for the port (default 5080), only when there is no
  `%ProgramData%\PhotoLibrary\config.json` yet; a port other than 5080 is written into a new config file. With a config
  file (upgrade, reinstall) the port is read from it and the file is never changed. Silent install: `/VERYSILENT /PORT=5092`.
  `/HTTPSPORT=5093` (task 5.4h, for checks) also writes the port for encrypted connections into a NEW config file; without it the server uses its default, 5443.
- Windows service `PhotoLibrary`: Automatic (Delayed Start), runs as the limited virtual account `NT SERVICE\PhotoLibrary`,
  recovery "restart after 5 s" on the first failure and after 60 s on later ones (the count is reset after 1 hour without
  failures), `sc failureflag PhotoLibrary 1` (so the wizard's exit code 3 restarts it). Started at the end.
- Event Log source `PhotoLibrary` (Application log; a registry key).
- Firewall rule `PhotoLibrary`: inbound TCP on the port AND on the port for encrypted connections (`HttpsPort` in the config file, else 5443; not when it is 0 or the
  same as the port), for the server exe only, **Private networks only**. One rule with both ports: the installer deletes the old rule and makes it new, so an update from 0.5.0 opens the second port by itself.
- Firewall rule `PhotoLibrary discovery` (task 4.9c): inbound UDP 5353, for the server exe only, **Private networks and local subnet only** (3.3i).
- Rights for `NT SERVICE\PhotoLibrary`: Modify on `%ProgramData%\PhotoLibrary` (config file, start-up log), Read and run
  on the program folder. The library folder is made by the service itself in the setup wizard.
- Upgrade (a newer installer over an older one): stops the service, replaces the files, sets everything again, starts.
- Uninstall: stops and deletes the service, takes back the folder rights, deletes both firewall rules, the Event Log
  source and the service's Windows profile (`%SystemRoot%\ServiceProfiles\PhotoLibrary`; `remove-service-profile.ps1`, its lines are in the
  uninstall log as "Service profile: ..."). When Windows still uses the profile, a one-time task `PhotoLibrary profile clean-up` removes it at the
  next restart. Never run that script by hand while PhotoLibrary is installed. It **never** deletes the photo library or `%ProgramData%\PhotoLibrary` (the config file), and says so.
- The setup log of a run is `%TEMP%\Setup Log <date> #<n>.txt` (every command and its exit code); `/LOG=<file>` writes it there instead.
- Silent uninstall: `& "$env:ProgramFiles\PhotoLibrary\unins000.exe" /VERYSILENT /SUPPRESSMSGBOXES /NORESTART`. It copies itself to
  `%TEMP%` and the first process ends at once: wait until the service and `unins000.exe` are gone.
- **The published exe can be started from any folder.** `dotnet publish` marks the build as published (assembly metadata
  `PhotoLibrary.PublishedBuild`, only when `_IsPublishing` is true), and a published build or a service reads `appsettings.json`
  and the web app from its own program folder. `dotnet run` and the tests keep the normal rule (the current folder). Before
  this fix (task 4.1d) a published exe started from another folder stopped at once with "ShutdownTimeoutSeconds must be
  between 1 and 120, but it is 0".


### 3.3d The library check and "library not found" mode (task 4.2)

Every start of the server (normal mode) first asks whether the `StorageRoot` folder is the right library (`LibraryIdentityRules`,
task 4.2a), **before any folder is made**. The folder holds a small marker file `photolibrary-library.json` with the library id; the
config file has the same id in `LibraryId`. What the server does (each decision is logged in the start-up log with the word
"Library check"):

| The folder | Config `LibraryId` | The server |
| --- | --- | --- |
| marker, same id | same | starts normally |
| marker | none | **adopts**: writes the folder's id into the config file, starts |
| old library (has `data/library.db`), no marker | none | makes the marker and writes the id into the config, starts (once) |
| missing, empty or no library | none | a new library: makes the folders and a marker, writes the id |
| no marker (missing, empty, other files) | an id | **library not found** |
| marker with another id | an id | **a different library** |
| marker broken (bad JSON, unknown format) or unreadable | any | refused, never a new id |

A refusal puts the server into **"library not found" mode**: it opens no library, makes no database, no folder and no file
in the storage folder (it only logs to the console and to the start-up log), and it answers:

- `GET /api/v1/server/info` with **503** and a JSON body (`LibraryNotFoundResponse`: reason, headline, explanation, steps,
  folder), plus `Retry-After`. Every other `/api/...` address answers 503 "Library not found". The phone app sees the 503 and shows
  "Server is off" (it does not log out and does not think it is another server).
- the web app as usual: its start gate reads the 503 and shows the message in easy English (which folder, "the disk may not be
  connected", what to do), and asks again every 5 seconds, so the page opens the photos by itself when the library is back.

The server looks at the folder again every `LibraryRecheckSeconds` (setting, default 30, 1 to 3600). When the right library is
back it asks for the same restart the setup wizard uses (in the same process; as a Windows service it stops with exit code 3 and the
service manager starts it again), so no restart by hand is needed. The recheck uses the settings read at start: after you change
`StorageRoot` or `LibraryId` in the config file you must restart the server. A new refusal reason is logged once (and, as a
service, written to the Event Log as event 2); "still not found" is not repeated.

**Never test this on `.devdata`:** the first start of the dev server on `.devdata` (a library from before markers) adds a marker file
there and writes `LibraryId` into `config.development.json` ("old library" row). Use a temp folder and `--ConfigFile` (the tests and
check 4.2 do). To try it by hand: start the server with its own config file, stop it, rename the library folder, start it again, open
the page, rename the folder back and watch the page open by itself.

### 3.3e Browser safety headers and the Content-Security-Policy (task 4.3a)

Every answer of the server (web app files, API answers, file links, the setup wizard, the "library not found" page, error answers)
carries three headers, set by the first middleware (`Server/Security/SecurityHeaders.cs`; the policy is ONE string there):

- `Content-Security-Policy`: `default-src 'self'; script-src 'self' 'wasm-unsafe-eval'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:;
  media-src 'self' blob:; connect-src 'self'; font-src 'self'; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'`.
  Scripts only from the server itself; `'wasm-unsafe-eval'` only lets the browser compile WebAssembly (Blazor needs it), it does not allow
  `eval()`. `'unsafe-inline'` is for **styles only** (Blazor writes `style` attributes). No `*`, no other site.
- `X-Content-Type-Options: nosniff` and `Referrer-Policy: no-referrer`.

If the web app is blocked by the policy the browser console says "Refused to ... because it violates the following Content Security
Policy directive". Every visual check fails on a console error, so a block is found by the checks. When you add something that loads
from another address (a font, a map, a script), change the policy string AND the tests in `Server.Tests/Security/SecurityHeadersTests.cs`.

**The phone app's page (task 4.3b).** The phone page (`https://0.0.0.1/`, `Mobile/wwwroot/index.html`) is served by the app itself, so the
server's header never reaches it. It has the same policy as a `<meta http-equiv="Content-Security-Policy">` tag, the first thing in
`<head>` (a meta policy only covers what comes after it). The text is:
`default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; media-src 'self' blob:; connect-src 'self';
font-src 'self'; object-src 'none'; base-uri 'self'; form-action 'self'`. Differences from the server policy (the only two; a test keeps it so):

1. **No `'wasm-unsafe-eval'`** in `script-src`: the app has no WebAssembly (the page runs `blazor.webview.js`).
2. **No `frame-ancestors`**: a meta tag cannot carry it (the browser ignores it and logs a console error). It is not needed: the page is the app's
   own WebView, no website can put it in a frame.

Nothing else is needed for the app: photos and videos are asked from the page's own address (`https://0.0.0.1/api/v1/files/...`, the app fetches
them from the server, `AppFileRequests`), the server API is called by .NET code (not by the page), and zoomed pictures are `blob:`. There is no
inline script or inline event handler in the page, the screens or the shared scripts (`PagePolicyTests` scans them; Blazor's `@onclick` is a
listener, not an inline attribute). Debug inspection (`WebViewCheck`, Playwright over the WebView's debug socket) still works: it does not need
`eval` in the page. If a policy block happens, the WebView console says "Refused to ... Content Security Policy"; every phone check fails on a
console error. **When you change one policy, change the other and the tests** (`Mobile.Tests/PagePolicyTests.cs`,
`Server.Tests/Security/PhonePagePolicyMatchesServerTests.cs`).

**Running a check against another checkout (gate 4.3).** To find out whether a failure is new, clone the repo into the git-ignored `.local` folder on a SHORT path (for example `.local\old`; the Android build fails on long paths, so not deeper than that), check out the older commit, run `dotnet build` there, then run the check from your normal folder with `$env:PL_CHECK_REPO_ROOT = "$PWD\.local\old"`: the check builds and installs THAT checkout's app and starts THAT checkout's server, but this folder's check code runs. Do not run the check program from the clone itself: Windows Firewall asks once per program path and an unanswered prompt becomes a Block rule that only an Administrator can remove (it breaks Part D of 3.8 and Part B of 3.5, which listen for the phone). Never check out another commit in your working folder.

**423 Locked after a cut (gate 4.3).** When the Wi-Fi goes off and on in the middle of a piece, the server may still hold the upload for the old request for a while and answers HEAD or PATCH with 423. The backup engine waits (3 s steps, 5 minutes at most) and keeps the upload; check 3.8 Part D prints how often it saw a 423 and, if it fails, the big file's own server-log lines (`UploadLogReader.ExplainFile`).

### 3.3f The README for the family PC (task 4.4a)

`README.md` (repo root) is written for the person who installs PhotoLibrary at home, not for developers. **When you change something it
says, change the README in the same commit**: the installer file name (`PhotoLibrary-Setup-<version>.exe`), the port, the paths
(`%ProgramData%\PhotoLibrary\config.json`, `...\logs`, `%ProgramFiles%\PhotoLibrary`), a screen text it quotes (wizard steps,
"Connect a phone", "Scan QR code", "Backup now", "Server is off", "Your photo library was not found"), the 4 GB limit, the 30 s recheck. `ReadmeTests`
(`Server.Tests/WindowsService/`) fail when the port, the paths, the service name, the installer name, the limits or the "library not found"
heading no longer match the code.

**Since task 4.6h (release 0.2.0) the README also teaches the family accounts**: the admin account is only for running the server and can never
see photos; "Add your family (and yourself)" (Invites page, QR code, 60 minutes, works once); "Create your account" on the phone; changing your own
password (web "Password", app Settings); what the admin can do (Users: Set storage limit, Turn off / Turn on, Reset password, Sign out of all
phones, Delete account only when empty; Report); "This account is turned off"; and "Updating from 0.1.0 (start fresh)" (uninstall, delete the old
library folder AND `%ProgramData%\PhotoLibrary\config.json`, install 0.2.0). Its numbered parts point to each other ("part 7"); the test
`Readme_PartNumbers_PointToTheRightHeadings` fails when a "part N" names a heading that is not there, so renumber with care. More tests:
`Readme_HasTheFamilySections`, `Readme_StartFresh_NamesTheConfigFile`, `Readme_InviteFacts_AreTheRealSettings` (`Auth:InviteMinutes` 60,
`Auth:MinPasswordLength` 8), `Readme_NameRules_AreTheRealRules` (3 to 32 characters, "Anna B" vs "anna_b"),
`Readme_TurnedOffWords_AreTheOnesTheServerAndTheAppsShow`, `Readme_ButtonAndLinkNames_ExistInTheScreens` (every bold button or link name must be in
the `.razor` file of its screen: rename a button and this test says so), `Readme_AdminStepWords_AreTheWizardsWords`,
`Readme_AdminOnThePhone_SaysWhatTheAppSays`, `Readme_ChangePasswordWords_AreTheRealOnes`, `Readme_Deleting_SaysOnlyAnEmptyAccountCanBeDeleted`.
The settings of the family accounts (`Auth:InviteMinutes` default 60, allowed 5 to 10,080; `Auth:InviteAttemptsPerMinute` default 10; `Auth:PairingCodeMinutes`
10) are set in `appsettings.json` or on the command line like `--Auth:InviteMinutes 5`; a family PC keeps the defaults (they are not in the README on purpose). The router (DHCP reservation) part is general advice and the Jio Fiber paragraph is written from public
information, not tested on a Jio router.

### 3.3g FFmpeg (task 4.8)

The Windows installer brings FFmpeg (from release 0.2.2; the released installer 0.2.1 does **not**). Proved with the installed service by check
4.1 Part B (section 7.3). Full plan, measurements and steps: [docs/tasks/4.8-ffmpeg-in-the-installer.md](tasks/4.8-ffmpeg-in-the-installer.md).

FFmpeg makes the small pictures (thumbnails) of videos. The server starts `ffmpeg.exe` as a separate program. Without it, videos still play,
but they show a grey box in the grid and stay "waiting" until a server start that finds FFmpeg.

**Why it ships inside the installer.** The Windows service runs under its own account (`NT SERVICE\PhotoLibrary`), and that account does not
see a user's PATH. On the family server FFmpeg was installed for the user only, so it worked in a terminal but the service did not find it,
and 462 videos had no thumbnail. A family member must never have to solve this. From 0.2.2 the server also looks in the `ffmpeg` folder next to
its own program. The order: `FfmpegPath`, then that folder (`ffmpeg\ffmpeg.exe`), then the PATH. A `FfmpegPath` that is set but wrong still means
"not found": nothing else is tried. The log line "FFmpeg found: ..." names the file that is used. The videos that waited get their pictures at the
first start that finds FFmpeg; nothing has to be done by hand.

To try your own build with the Debug server: copy `.local\ffmpeg\9.1\ffmpeg.exe` to `src\PhotoLibrary.Server\bin\Debug\net10.0\ffmpeg\`, start the
server (or run check 2.7), and delete that folder afterwards, so other runs use the PATH again.

**The trap: `FfmpegPath` in a user's profile folder.** `winget install Gyan.FFmpeg` puts FFmpeg inside the user's profile. Do not point `FfmpegPath`
there: the service account normally may not read a user's profile. The log then says "there is no ffmpeg there", although you can see the file. The PATH is
not searched as a second try, because a set `FfmpegPath` always wins. Until 0.2.2, on an installed server:
1. Copy `ffmpeg.exe` to a folder that every account can read, for example `%ProgramData%\ffmpeg`. Not into the PhotoLibrary folders.
2. Put its full path in `%ProgramData%\PhotoLibrary\config.json` as `"FfmpegPath"` (write backslashes twice).
3. Restart the **PhotoLibrary** service.

**How it gets into the installer (4.8c).** `publish.ps1` runs `build-ffmpeg.ps1` first (it uses the finished, checked program if there is one)
and copies it to `artifacts\windows\server\ffmpeg`: `ffmpeg.exe`, `NOTICE.txt`, `licenses\`, `source\` (FFmpeg's source and our `build.sh`).
`assert-ffmpeg-folder.ps1` then stops unless every file is there and `ffmpeg.exe` and the source have the SHA-256 of `ffmpeg.json`.
`build-installer.ps1` runs the same check before it packs. The installer puts the folder into `%ProgramFiles%\PhotoLibrary\ffmpeg`; an
update over an older install adds it, uninstall removes it (photos and thumbnails stay).

**Build it** (no Administrator; the first time it downloads about 158 MB):

```powershell
powershell -ExecutionPolicy Bypass -File deploy\windows\build-ffmpeg.ps1
```

You should see "FFmpeg 9.1 is ready" and the SHA-256 after about 4 to 5 minutes. The result is `.local\ffmpeg\9.1`: `ffmpeg.exe`, `licenses\`, `source\`
and `NOTICE.txt`. Run it again and it only says "already built". `-Rebuild` builds again; `-Twice` builds in two folders and compares the programs.
What it is built from (version, files, SHA-256) is in `deploy\ffmpeg\ffmpeg.json`, the FFmpeg switches in `deploy\ffmpeg\build.sh`.

**Reading test** (needs a normal FFmpeg on the PATH, which makes the test clips; about 3 minutes):

```powershell
powershell -ExecutionPolicy Bypass -File deploy\windows\test-ffmpeg.ps1 -Library .devdata\library
```

You should see PASS on every line. Each picture must be byte for byte the one a normal FFmpeg makes. The library folder is only read.

**Why we build our own small FFmpeg.** We only read H.264, HEVC, VP9 and ProRes (and old 3GP) from MP4 and MOV and save one frame. We compared:

| | A: ready-made LGPL build (BtbN) | B: our own small LGPL build (**chosen**) |
| --- | --- | --- |
| Pictures from our test videos | all correct | all correct, exactly the same |
| Other libraries inside | about 90 | none |
| Licence work | licence texts of all, source of about 15 | one source file, one licence, a notice |
| `ffmpeg.exe` | 138 MB | 8 MB |
| Added to the installer | about 55 MB plus more source | about 15 MB with the source |
| Build time | none | under 4 minutes, plus the first set-up |
| AV1 videos | yes | no |

**What the licence asks (LGPL 2.1 or later; our reading, not legal advice).** The installer must carry the exact FFmpeg source, our build script,
the licence text and a notice that names FFmpeg. Never build with `--enable-gpl` or `--enable-nonfree`. Patents on H.264 and HEVC are a separate
question: ask a lawyer before selling the app.

**How the build stays the same every time:**
- The source is the official `ffmpeg-9.1.tar.xz`. Its version and SHA-256 are pinned, and its signature was checked.
- The build tool is MSYS2. It lives in `.local\ffmpeg` (git-ignored), needs no Administrator rights and installs nothing on the PC. Its package files are
  pinned by SHA-256 too.
- The program gets a fixed date instead of the build time. Then two builds are byte for byte the same, and we can pin the SHA-256 of our own
  `ffmpeg.exe`. Proved in two folders on one PC; the other PC is still to be tried.
- **Keep a USB copy of `.local\ffmpeg\download\9.1`** (build tool files and source, about 158 MB). Old files can disappear from the download
  servers. Copy the folder to the same place on the other PC and the script downloads nothing.
- Never commit the program, the source archive or MSYS2.

**Good to know:**
- The temporary frame is **BMP**, not PNG: FFmpeg needs an extra library to write PNG, and none for BMP. The thumbnails stay WebP.
- **AV1 videos get no picture** with this build. AV1 is on the Backlog.
- **Security updates are our job.** A new FFmpeg version means: change the version and the checksums in `ffmpeg.json`
  (leave `programSha256` empty first; the script prints the new one) and the version in `NOTICE.txt`, build with `-Twice`, run the reading test and
  make a release. Look at ffmpeg.org before every release.

### 3.3h The server's key file (task 4.9b)

- `data\server-identity.key` in the library folder: the key pair with which the server proves to a phone that it is the same server. The
  server makes it at its first start. **Never put it in git, a chat or a mail.** Whoever has it can pretend to be this server.
- Only the account that started the server may use the file. Look at it with `icacls <library>\data\server-identity.key`: one line, one account.
- **The installed service and you are two accounts.** A library that was started once by hand (`dotnet run`) has a key file that the service
  cannot read, and the other way round. The server still runs. Its log says "The server key file ... cannot be used", and
  `GET /api/v1/server/key` and `POST /api/v1/server/prove` answer 503. To repair it, take over the file as Administrator (`takeown`, then
  `icacls <file> /grant "<account>:F"`) and restart the server as the right account: it puts the rights right by itself. Do not delete the file: a new key means
  that every phone must connect again.
- The limit `Auth:ProofAttemptsPerMinute` (default 20, allowed 1 to 10,000) is in `appsettings.json`.

- **Moving a library:** File Explorer cannot copy the key file of the installed service. The README (part 9) has the command
  (`robocopy ... server-identity.key /B /COPY:DATSO` as Administrator; checked on 2026-12-27: the copy keeps the owner-only rights).

### 3.3i The announcement on the home network (task 4.9c)

- An installed server says on the home network where it is (mDNS / DNS-SD, UDP 5353), so a phone can find it when its address changed. It says only
  `_photolibrary._tcp`, the server id, the port and its IP address.
- Setting `AnnounceOnNetwork`: true in `appsettings.json`, **false in `appsettings.Development.json`**, and false for every test and check (a
  copy of `.devdata` has the same server id). Only check 4.9 switches it on, for its own temp server. `ListenOnNetwork` false switches it off too.
- It works only on Windows, in normal mode, after the setup, and on networks that Windows calls **Private**. In the log: "The server is announced on
  the home network at ...". No such line within a few seconds: look at `Get-NetConnectionProfile` (`NetworkCategory` must be `Private`).
- "The server cannot announce itself on the home network now" is one warning, not a fault of the rest. It tries again every 5 s.

**The phone side (task 4.9d).** When the saved address does not answer, a logged-in phone listens on the Wi-Fi (at once, then once a minute),
asks a found address only the proof question, and saves the new address only when the proof is right for that address and port.
- The app has the permission `CHANGE_WIFI_MULTICAST_STATE` for this. Android gives it without asking the person.
- One log line per search with counts only, for example "Server search: not found, 3 refused (2 wrong network, 1 no proof)".
- The emulator has no multicast. A **Debug** build reads pretend announcements from the app's file `files/pretend-announcements.json`
  (a list of `name`, `address`, `port`, `text`). It replaces only the listening: every address rule and the proof stay on. The Release build does
  not have this code (check 3.5 Part C looks for it).

### 3.3j Encrypted connections, the server part (task 5.4b)

- Setting `HttpsPort`: **5443** in `appsettings.json`, **5444 in `appsettings.Development.json`** (the dev server needs it since HTTPS only: without it no phone and no other computer can use the dev server; a phone on the Wi-Fi needs a Private-network firewall rule for TCP 5444, which only the owner adds). If it is the same as `Port` (an older server may already use 5443), the server starts without HTTPS and says why.
  The normal HTTP port works as before. The installer opens both ports in one firewall rule (task 5.4h, 3.3c).
- Every test and check server gets `--HttpsPort 0` or its own free port, so none can take the family server's port. A server you start with
  `--no-launch-profile` runs as Production: add `--HttpsPort 0`.
- The certificate is made at each start from `data\server-identity.key`; only its public key matters. Setup mode and "library not found"
  mode have no HTTPS. If the port is used by another program, or the key file is damaged, the server still runs, without HTTPS, and the log says why.
- On Windows the server keeps **one saved Windows key per library folder** while it runs, named `PhotoLibrary-https-<hash of the folder>`, in
  `%APPDATA%\Microsoft\Crypto\Keys` of the account that runs it (outside the library). A clean stop removes it; a killed server leaves at most
  one, and the next start of the same library replaces it. A second server on the same folder runs without HTTPS.
- Try it on a temp library: add `--HttpsPort 58443` to the start line, then `curl.exe -k https://localhost:58443/api/v1/server/info`
  (`-k` because the certificate is self-signed).
- `server/info` has `httpsPort` (empty when HTTPS is not running). The admin's warnings are in `GET api/v1/admin/overview` (`warnings`); the
  Users and Report pages show them. "This server has a new security key" (`newKeyWarning`) stays until the old key file is copied back, or until the admin
  closes it with its button (`POST api/v1/admin/new-key-warning/close`). It comes back only when the key changes again.
- **HTTPS only (version 0.6).** There is no switch. From the network, plain HTTP answers only:
  - `GET api/v1/server/info` (says `httpsOnly: true` and `httpsPort`) and `POST api/v1/server/prove` (task 4.9);
  - for a `GET` or `HEAD` outside `/api`, a small help page that names the secure address.
  - Everything else gets **503** with "Update the app: ..." before the body is read, never 401 (a phone keeps its login). A new endpoint is refused by default
    (`Server/Networking/PlainHttpGuard.cs`, guard tests `PlainHttpGuardTests`).
  - "On the server PC" is the address of the connection (loopback), never the Host header. A reverse proxy on the same PC would make every request look local: do not put
    one in front of the server.
  - A check or test that plays a phone or a browser on the network starts the server with `--PretendConnectionsAreFromTheNetwork true` (Debug builds only), so that
    `localhost` and `adb reverse` count as the network. Server tests send the header `X-Test-From` instead (`tests/PhotoLibrary.Server.Tests/FromAddress.cs`).
  - If HTTPS cannot run (port used, damaged key, `HttpsPort` 0 or the same as `Port`), phones get nothing: the Users page on the server PC says why.
  - The Users page, part "Phones that still need the update" (`GET api/v1/admin/encryption`), lists phones that were not seen encrypted, and the secure web addresses with a QR code.
  - A Development server without `ListenOnNetwork` listens on `localhost` only, as before.
- Tests: `dotnet test --filter "FullyQualifiedName~Https"` (they start real server processes; about 2 minutes).

### 3.3k Encrypted connections, the phone part (tasks 5.4c and 5.4d)

- Settings on the phone says "Connection: encrypted" or "Connection: not encrypted yet". The log (`adb logcat -s PhotoLibrary`) has one line per try: "Encrypted connection: on", "not yet (...)" or
  "later, the app is loading". "not yet (CannotReach)" usually means that the firewall blocks port 5443.
- **The release app begins only with HTTPS** (QR code, invite, typed address), and sends nothing private over plain HTTP to a server with `httpsOnly`. The **Debug** app may use
  plain HTTP to `127.0.0.1` only (`MauiProgram.cs`): the phone checks reach their small servers there with `adb reverse`. A check that uses another address needs HTTPS.
- A phone that used a server encrypted never uses plain HTTP with it again, also after log out and "Change server". For a test with the same server id and no HTTPS, uninstall the Debug app first.
- The servers of the visual checks run with `--HttpsPort 0`; only check 5.4 switches it on.
- Starting the app right after `am force-stop` can crash it inside Android 16 while the old window is still closing: `PhoneApp.StopAsync` waits for that. Right after a cold start wait until
  the emulator is quiet: its own apps load for about two minutes, and our app can then need more than the check's 20 s.

### 3.4 The dev accounts (admin and member)

Since release 0.2.0 an admin runs the server and owns no photos, and a member owns the photos (docs/tasks/4.6-phase-4c-overview.md).
So there are TWO dev accounts, with clear, separate names. The checks read the variables from the environment and never print them.

| Account | Name | Password | What it is for |
| --- | --- | --- | --- |
| **dev member** | `PL_DEV_USER` (on the first PC the old dev user `devadmin`: it owns the photos of the dev library, and a name cannot change because the library folder is named after it) | `PL_DEV_PASSWORD` | web login, phone login, photos, trash, uploads, `server/status` |
| **dev admin** | `PL_DEV_ADMIN_USER`, default `dev-server-admin` | the same `PL_DEV_PASSWORD` | only `admin/...` calls (library report, phone addresses) on the dev library |

The two names must differ (the check tool refuses to start otherwise). Forgot the password? Reset `.devdata` as above (3.3).

**The forgotten admin password: the reset on the server PC (task 4.10d).** `PhotoLibrary.Server.exe reset-admin-password` (installed: Start
menu, **PhotoLibrary**, **Reset the admin password**) asks for Administrator by itself (one UAC prompt, only from a real window, never from a
pipe), shows the admin's user name, reads the new password twice with the keys hidden, checks it with the server's rules, makes one safety
copy in `backups/db`, and changes ONLY the admin's row and refresh tokens in one transaction. It works while the service runs (a browser of the
admin is signed out within `Auth:AccountGateRefreshSeconds`, 30 s) or is stopped; a missing library (exit 3), a damaged database (exit 4) or a
database of another version (exit 1) is only reported. Exit codes: 0 done, 1 not changed, 2 handed to the Administrator window, 3 library,
4 database, 5 not Administrator, 6 database busy (it waits `ResetBusyTimeoutSeconds`, 30). Without `--ConfigFile` it reads the MACHINE config
file: **on the first PC (the family's server) never run it without `--ConfigFile` for development** (only the owner runs the real reset). For a
try on a temp server use `dotnet run --project src/PhotoLibrary.Server --no-launch-profile -- reset-admin-password --ConfigFile <temp config.json>`
in a console that runs as Administrator, or check 4.10 (7.1). The Debug-only switch `--pretend-administrator` (refused unless the config file
is inside a `.local` folder, left out of Release builds) lets check 4.10 run it without Administrator and type into its input.

**The checks' own servers** (3.2, 3.3 Part B, 3.4, 3.5, 3.7, 3.8, 3.R, 3.R-web) are new and empty. `VisualChecks/Accounts/CheckAccounts.cs` sets
them up like a family does: the setup makes the admin `check-admin` (a random password that is never shown), the admin makes an invite, and the
dev member accepts it with `PL_DEV_USER` / `PL_DEV_PASSWORD`. So the member's name must follow the member rules (3 to 32 characters: letters,
digits, space, `.`, `-`, `_`). A check uses the admin only for `admin/...` calls; the member does everything else.

**The dev library `.devdata`** was converted ONCE on 2026-12-20 by `tools/PhotoLibrary.DevDataConvert` (3.4a). Its checks (2.4 to 2.7, 3.3 Part A)
log in as the dev member; admin calls on a copy of it (the library report, the phone addresses) log in as the dev admin.

### 3.4a The one-time conversion of `.devdata` (task 4.6c)

Only needed again if `.devdata` is made new from an OLD copy (one whose only admin owns the photos). The tool is for developers: it is
**not** in the installer, the release folder or the apps (a test guards this). What it does, in this order:

1. **Refuses** unless: the folder is exactly `<repo>\.devdata`; nothing answers on the dev port (read from the server's `appsettings.json`);
   no other program holds the database; the database already has the `AddFamilyAccounts` migration (it never migrates; start the dev server
   once, which also copies the database to `.devdata\backups\db`, then stop it); and the dev user is the ONLY admin.
2. **Backup first:** the database is copied with SQLite's backup API to `.local\devdata-backup\library-<yyyyMMdd-HHmmss>.db` (one single file),
   opened again, and its row counts and SQLite's integrity check are compared. No good copy, no change.
3. **One transaction**, through ASP.NET Core Identity: the dev user loses the `Admin` role and gets `User`; its refresh tokens are ended (else
   the old admin tokens would live on); the new admin (`PL_DEV_ADMIN_USER`, password `PL_DEV_PASSWORD`) is made and gets `Admin`. If any
   other table would change, nothing is saved.
4. **Proof:** the row counts of every table before and after (only `AspNetUsers`, `AspNetUserRoles`, `AspNetRoles` and `RefreshTokens` may
   differ) and the number of files in `library` and `thumbs` before and after (must be the same; the tool never writes there).
5. A second run says "Already converted" and changes nothing (not even a backup).

```powershell
# try it first on a copy (a migrated copy of the database and 120 sample files in .local\devdata-trial)
dotnet run --project tools/PhotoLibrary.DevDataConvert -- --make-trial-copy
dotnet run --project tools/PhotoLibrary.DevDataConvert -- --trial
# the real run: the dev server must be STOPPED
dotnet run --project tools/PhotoLibrary.DevDataConvert
```

**Put the backup copy back** (only if something looks wrong; the dev server stopped): copy
`.local\devdata-backup\library-<time>.db` over `.devdata\data\library.db` and delete `library.db-wal` and `library.db-shm` next to it.
The copy is the state before the conversion (it already has the 0.2.0 migration, as the tool requires).

---

## 4. The web app

Open `http://localhost:5080` in Chrome. The server serves the web app itself, so there is nothing else to start.
You should see the login page; after login, the Photos page with months, newest first.

After you change code in `PhotoLibrary.Web` or `PhotoLibrary.UI`: stop the server, run `dotnet build`, start the server,
and reload the page (Ctrl+F5 for a hard reload).

### 4.1 From a phone on the same Wi-Fi

1. The PC and the phone are on the same Wi-Fi, and the PC's network profile is **Private** (1.5).
2. Find the PC's address: the server prints it when it starts (the log line `Open http://192.168.31.5:5080 on your phone`),
   or run `ipconfig` and look for "IPv4 Address" of the Wi-Fi adapter. The last page of the setup wizard lists it too.
3. On the phone's browser open `http://<that address>:5080`.

You should see the same login page. If it does not load: firewall rule (1.5), a different Wi-Fi (guest network or "client
isolation" blocks it), or the router gave the PC a new address (look again with `ipconfig`).

**"Cannot reach the server" in the browser although the server runs:** the browser keeps old site data for
`localhost:5080` (for example from another build). Fix it in section 11.6.

---

## 5. The phone app (Android, Debug)

### 5.1 Build and install on a phone

Phone side, once: **Developer options** on, **USB debugging** on (see 5.2 for ColorOS). Plug the phone in with a USB cable
(file-transfer mode), unlock it, and allow "Allow USB debugging?" on the phone.

```powershell
& "$env:ANDROID_HOME\platform-tools\adb.exe" devices
```

You should see your phone's serial and the word `device` (not `unauthorized`, not `offline`). Then:

```powershell
dotnet build src/PhotoLibrary.Mobile -t:Run
```

It builds, installs and starts the Debug app (the first time takes a few minutes). `-t:Install` installs without starting.
Rules for Debug builds:

- Never `adb install` a Debug build: it uses fast deployment, so the `.apk` alone is not a working app. Always use
  `-t:Run` or `-t:Install`.
- Build from a **short folder path** (see 11.1): the Android resource tool fails on very long paths.
- With two devices connected (phone + emulator) name one: `$env:ANDROID_SERIAL = '<serial>'` before the build, or use
  `--device <serial>` for the checks.

After switching between Debug and Release builds the app is signed differently: run
`& "$env:ANDROID_HOME\platform-tools\adb.exe" uninstall com.suhel.photos` first. **Warning:** this deletes the app's login,
backup list and permissions.

The app finds your dev server by address: on the Connect screen type `http://<PC address>:5080` (4.1), or scan the QR code
from the web page "Connect a phone".

### 5.2 USB debugging on ColorOS (the Oppo F19 Pro+)

- Developer options needs **USB debugging** on, **USB mode = File transfer**, and **Stay awake** on.
- ColorOS refuses `adb shell settings put global ...` (no `WRITE_SECURE_SETTINGS`). That is normal: the checks handle it
  and stop with a plain message if "Stay awake" is not already set.
- `adb install` may ask for a confirmation on the phone screen ("Install via USB"): tap Allow within a few seconds.
- **An install that takes more than 3 minutes: look at the phone.** Google Play Protect may be asking **"Send app for a
  security check?"** about PhotoLibrary (our builds are unknown to it). The install, and a phone check with it, waits
  until the question is answered; left alone, it took 60 minutes. "Don't send" keeps the app on this phone and the
  install goes on at once. On the Oppo, Claude Code may tap "Don't send" on this question about our app (owner, 2026-12-30). **Never turn Play Protect off**, and do not
  change any other security setting. Any other window (for example "Unsafe app blocked") is not this case: do not tap
  it away, find out why first.
- Unplugging and replugging often shows `unauthorized`: unlock the phone and accept the prompt again. If no prompt
  comes: Developer options, "Revoke USB debugging authorizations", replug, accept.
- ColorOS may kill background apps. The app has a card ("Did your phone stop the backup?") that links to the battery
  settings. For tests: Settings, Apps, PhotoLibrary, Battery usage, "Allow background activity".
- The test phones: the Oppo (serial `DM9PU8JRDEEIBQOF`, Android 13) and the emulator (`emulator-5554`). `adb devices`
  always gives the real serials.

### 5.3 Emulators (virtual phones)

Two virtual phones are set up (`& "$env:ANDROID_HOME\emulator\emulator.exe" -list-avds`):

| Virtual phone | Android | Serial | Use |
| --- | --- | --- | --- |
| `PL_Pixel9_API36` (default) | 16 (API 36) | `emulator-5554` | screen-size checks, 3.1 to 3.8 on a second device |
| `PL_Pixel5_API29` | 10 (API 29) | `emulator-5554` | only check 3.8 Part A (native path; its WebView is too old for the page) |

Needs **Windows Hypervisor Platform** (Windows Features; as Administrator
`Get-WindowsOptionalFeature -Online -FeatureName HypervisorPlatform` should say `State : Enabled`).

Start (the server address after `--server` only has to be a valid URL; the emulator checks need no server):

```powershell
dotnet run --project tools/PhotoLibrary.VisualChecks -- --server http://localhost:5091 --check emulator-start > $env:TEMP\emu-start.txt 2>&1
Get-Content $env:TEMP\emu-start.txt -Tail 5
```

Send the output to a file (as above): the emulator inherits the pipe, and a reader would wait until the emulator ends.
You should see the serial (normally `emulator-5554`). The first start is cold (about 70 to 90 s), later starts load a snapshot (about 20 s).

- **Choose Android 10:** set `$env:PL_EMULATOR_AVD = 'PL_Pixel5_API29'` before `emulator-start`, `emulator-stop` and the check.
  Android 16 is the default (clear the variable: `Remove-Item Env:PL_EMULATOR_AVD`).
- **Cold start (after a hang or a half-drawn screen):** `$env:PL_EMULATOR_COLD = '1'` before `emulator-start`.
- **See the window:** `$env:PL_EMULATOR_WINDOW = '1'`.
- **Stop:**

```powershell
dotnet run --project tools/PhotoLibrary.VisualChecks -- --server http://localhost:5091 --check emulator-stop
```

  It waits until the emulator is really gone (up to 20 s). A new start before that fails.
- Use it: add `--device emulator-5554` to any phone check, or `$env:ANDROID_SERIAL = 'emulator-5554'` for a build.
- The emulator has no Google Play (so no QR scanning, check 3.5 Part B runs on the Oppo only) and its WebView (version 133)
  does not update. It reaches the PC at `10.0.2.2`, not at the PC's Wi-Fi address.
- If the app crashes at start with "File does not contain a valid CIL image" after an interrupted install:
  `adb -s emulator-5554 uninstall com.suhel.photos`, then install again.
- **A snapshot start brings back the app of the snapshot's day.** Loading `default_boot` also puts the virtual phone's storage back,
  but the build keeps its own note "already installed" on the PC (`src\PhotoLibrary.Mobile\obj\Debug\net10.0-android\android-x64\upload.flag`),
  so a plain `dotnet build ... -t:Install` after a restart says "up-to-date", skips the upload, and the old app crashes at start. The checks
  delete that file before every install (since gate 4.5a), so they always upload. By hand: delete the file, then run `-t:Install`.

---

## 6. Tests

All tests (about 2,850; the server and backup projects take 2 to 3 minutes each):

```powershell
dotnet test
```

You should see one `Passed!  - Failed: 0, Passed: N ...` line per test project and exit code 0.
Show only the result lines: `dotnet test 2>&1 | Select-String "Passed!|Failed!|error"`.

One project:

```powershell
dotnet test tests/PhotoLibrary.Backup.Tests
dotnet test tests/PhotoLibrary.Mobile.Tests
```

(The projects: `Core`, `Server`, `UI`, `Mobile`, `Backup`, `VisualChecks` under `tests/`, each named `PhotoLibrary.<X>.Tests`.)

One test, or a few, by name (a part of the name is enough):

```powershell
dotnet test tests/PhotoLibrary.Backup.Tests --filter "FullyQualifiedName~ThePermissionCard_HasOneClearSentence"
```

You should see `Passed: 1`. See the names in a project without running: `dotnet test tests/PhotoLibrary.Core.Tests --list-tests`.


**Server tests since task 4.6d.** The admin owns no photos, so the test helper `ApiTestServer` has two people: `AdminName` / `AdminPassword`
(the account the setup makes; `LoginAdminOkAsync`, `SetupAndLoginAdminAsync`) and `MemberName` / `MemberPassword` (a member, made on first use by
`EnsureMemberAsync`; `LoginOkAsync` and `SetupAndLoginAsync` log in as the MEMBER, and the test photos are the member's, in `library/member/...`).
`tests/PhotoLibrary.Server.Tests/Family/` has `FamilyWorld` (admin, two members, real photos with thumbnails and signed links) and the 4.6d tests:
`AccessLevelTests` (every endpoint has one level; the plan's table), `AdminHasNoLibraryTests`, `AccountStateTests` (turn off, sign out), `PasswordAndWarningTests`.

Rules for new tests (from `CLAUDE.md`): xUnit, simple and readable, named in plain words
(`SamePhoto_IsDetectedAsDuplicate`). Add tests with every change and list them in your notes.

**What "flaky" means here:** a test that fails sometimes with no code change, and passes when you run it again. In this
repo it was a test that used a temp folder that was still in use (`DatabaseStartupTests.Database_has_table`, fixed). What
to do: run the failing test alone 3 times. If it passes every time, note it and move on. If it fails the same way twice, it
is a real bug: do not retry until it goes green, find the cause. Never skip or delete a test to get green.

---

## 7. Visual checks

A visual check is a program (`tools/PhotoLibrary.VisualChecks`) that opens the real server in headless Chrome, or drives a
real phone with `adb`, checks what it sees and saves screenshots. It prints `PASS` / `FAIL` per step; exit code 0 = every step
passed, 1 = a step failed, 2 = wrong arguments or a server / device it could not reach.

The command form:

```powershell
dotnet run --project tools/PhotoLibrary.VisualChecks -- --server http://localhost:5080 --check <name> [--device <serial>] [--out <folder>]
```

- `dotnet run --project tools/PhotoLibrary.VisualChecks -- --help` lists every check.
- **Run `dotnet build` first** for any check that starts the built server or installs the app.
- **Only ONE check runs at a time** (a lock file); a second one refuses to start and names the running one.
- **Screenshots** go to `.local\shots\<check name>\` in the repo (change with `--out`). The reports of
  3.R are `report-<device>.md` and `report-web.md` in the check's folder.
- `--device <serial>` (or `$env:PL_DEVICE`): needed when more than one phone or emulator is connected. The check never guesses.
- Big temp copies go to `.local\PhotoLibrary.VisualChecks` in the repo (not C:), small temp servers to its `temp` folder (section 1.2a).
- Switches like `PL_CHECK_33_ONLY_B=1` or `PL_CHECK_3R_PROFILES=P0,P1` run only a part: that is **not a formal run**. Use them only
  to hunt a failure.

### 7.1 The checks

"Dev server" = start it first (3.1) on port 5080 and have `PL_DEV_USER` / `PL_DEV_PASSWORD` set. Times are from `CLAUDE.md`
or the task notes; "not timed" means nobody wrote it down.

| Check | What it tests | Needs | Command (add `--device <serial>` for phone checks when 2+ devices) | Time |
| --- | --- | --- | --- | --- |
| `2.1d` | Signed file links: small/preview/original without login, changed link gives 403, video plays and seeks | dev server | `... --server http://localhost:5080 --check 2.1d` | not timed |
| `2.2b` | The server serves the web app at `/` and `/login`, desktop and phone size | dev server | `... --server http://localhost:5080 --check 2.2b` | not timed |
| `2.2` | Web shell: login, wrong password, reload, automatic refresh (start the server with `--Auth:AccessTokenMinutes 1`), log out | dev server | `... --server http://localhost:5080 --check 2.2` | not timed |
| `2.2f` | Everything of 2.2 through the network address; two tabs, one refresh | dev server | `... --server http://localhost:5080 --check 2.2f` | not timed |
| `2.3` | Setup wizard on its own temporary empty server (all steps, restart; since 4.6f step 2 says the admin account is only for running the server, step 5 links to "Invite a family member", and "Open the admin pages" lands on the admin's users page; since task 4.10b step 5 shows the admin's first recovery code in 5 groups of 4, "Open the admin pages" and the invite link wait until "I have written the code down" is ticked, and after the setup the code is on no page any more). With `PL_SERVER_EXE` set to the published exe (3.3b) it tests the self-contained build | nothing running; port of `--server` free; `dotnet build` first | `... --server http://localhost:5091 --check 2.3` | not timed |
| `2.4` | Photo grid: months, squares, lazy loading, a big made-up library on Debug AND a Release build (publishes it, about 30 s). Release must give at least 55 frames/s and no frame over 100 ms, also for a drag that selects 1,000 photos (task 5.1h, phone size). Run it alone: other work on the PC makes slow frames | dev server | `... --server http://localhost:5080 --check 2.4` | not timed (publishing the Release build alone is about 30 s) |
| `2.5` | Photo viewer: next/previous over every month, download, video, Back, zoom, swipe, taps | dev server | `... --server http://localhost:5080 --check 2.5` | not timed (it walks the whole library) |
| `2.6` | Trash on temp copies of `.devdata` (it deletes, so never on the real one) | dev server only for the login | `... --server http://localhost:5080 --check 2.6` | not timed (it copies `.devdata`) |
| `2.7` | Video posters on a temp copy, without and with FFmpeg | dev server for the login, `ffmpeg` on PATH | `... --server http://localhost:5080 --check 2.7` | about 2 min + the copy |
| `3.1` | The app installs and starts on the phone (its version is read from `ApplicationDisplayVersion` in the Mobile project, never typed into the check); Connect screen; the Content-Security-Policy is live in the page (an inline script is blocked, task 4.3b) | phone | `... --server http://localhost:5091 --check 3.1 --device <serial>` | about 1 min |
| `3.2` | Connect, login, wrong addresses, saved login safe, other server, log out | phone, `dotnet build` first | `... --check 3.2 --device <serial>` | about 3.5 min |
| `3.3` | Photos, viewer, video, Download, trash, Back (Part A over home Wi-Fi on the dev library, Part B on its own small library) | phone **on the home Wi-Fi**, dev server | `... --server http://localhost:5080 --check 3.3 --device <serial>` | 8 to 15 min |
| `3.4` | "Server is on / off" chip (and "library not found", step 9) | phone, `dotnet build` first | `... --check 3.4 --device <serial>` | 12 to 15 min |
| `3.5` | QR pairing: A web, B phone with the real scanner, C Release app has no debug code. `PL_CHECK_35_PARTS=A,B,C` | phone for B | `... --server http://localhost:5091 --check 3.5 --device <serial>` | A about 3 min; A+B+C about 12 min |
| `3.7` | The backup engine on the phone (fingerprints, upload, resume after kills) | phone | `... --check 3.7 --device <serial>` | about 25 min on the Oppo with `PL_CHECK_37_4GB=1`; the emulator runs fewer steps. Since task 5.2c steps 4 and 9 also check the backup choice (4b, 9c: a pretend camera folder and WhatsApp folder; "camera only", "everything", no camera photos, a half upload outside the choice). An emulator runs step 9 only when it is named: `PL_CHECK_37_STEPS=4,9` (not a formal run; needs about 2.4 GB free on the virtual phone) |
| `3.8` | Backup on the phone: permissions, real backup run, the Backup tab, Doze, Wi-Fi off/on (D), the Release app (R). Since task 5.3e also the switch "Automatic backup" (B13). Since task 5.2d tab step B12 checks the backup choice ("Camera only" / "Everything": question and Back, warning, lock while running, what reaches the server; alone with `PL_CHECK_38_TAB_STEPS=B12`); the other backup steps choose "Everything" first, because their test files are not in the camera folder | phone, `dotnet build` first | `... --check 3.8 --device <serial>` | Part A about 8 min; the whole check is not timed |
| `3.R` | The app on every screen size (pretend phones), rules R1 to R9, writes a report. On an emulator it first restarts the emulator **cold** (never Quick Boot; since gate 4.5a) and gives the WebView debug link 60 s instead of 20 s | phone or emulator, `dotnet build` first | `... --check 3.R --device <serial>` | about 10 min on the Oppo, much longer on the emulator (run in slices with `PL_CHECK_3R_PROFILES`; each slice adds a cold start of about 1.5 to 2 min). Since task 4.9f every pretend phone also shows the message "Your server's security key has changed" on Photos, Backup, Trash and Settings (the check puts another saved key into the app); `PL_CHECK_3R_ONLY_KEY_BOX=1` measures only that message (not a full run). `PL_CHECK_3R_HOLD_LIST=1` holds the photo list back for 8 s, to prove that the check waits for it before it opens the last photo. Since task 5.1h also the screens of selecting many photos (`ScreenFitCheck.Selection.cs`; the camera and navigation variants only the bar and the message with Undo). Since task 5.2d also the backup choice: the card, both questions and the note "New: choose what to back up" |
| `3.R-restore` | A helper: puts a phone back (size, density, rotation) after a killed 3.R | phone | `... --check 3.R-restore --device <serial>` | seconds |
| `3.R-web` | The web app at 10 window sizes, zoom 200 %, bigger text; report. Since gate 4.6j it also logs in as the check server's ADMIN (a fresh browser window) and measures Users (top, end, the quota dialog), Invites (empty, with a QR, end), Report (top, end), Password and the `/invite` page at every size. Since task 5.1h also selecting many photos: the bar with the month titles as checkboxes, the sentence about the limit (its server allows 51), the end of the page, the question, the message with Undo. Since gate 4.10f also the admin's Recovery code card with a new code (top, end) and the `/forgot-password` page (with its messages; no real recovery: the other sizes still log in with the same admin password). Since task 5.4g its server runs with HTTPS, so the Users page with its secure address and QR code is measured too | nothing running | `... --server http://localhost:5091 --check 3.R-web` | not timed |
| `4.1` | Windows server. A: the published exe on a temp config (setup and normal mode, web app at 2 sizes, writes nothing outside its temp folder; A6: with no FFmpeg on the server's PATH an uploaded video gets its picture from the `ffmpeg` folder next to the exe; A3c: HTTPS on its own free port shows the library's key). B (only with `PL_CHECK_41_OWNER_PRESENT=1`): installs the real service on ports 5092 and 5093 (HTTPS), checks it (also that the service makes video pictures with the installed FFmpeg, an update from the real 0.5.0 and a copied library), uninstalls, puts the PC back (section 7.3) | `build-installer.ps1 -Publish` first; `ffmpeg` + `ffprobe` on the PATH (they make A6's video); for B the owner at the PC (UAC prompt) | `... --server http://localhost:5091 --check 4.1` | A about 1 min; A + B about 10 min (not measured yet with the new steps) |
| `4.1-restore` | Puts the installed server back when check 4.1 Part B with the one-run switch was cut off (7.3a). Does nothing when nothing waits | the owner at the PC (UAC prompt) | `... --server http://localhost:5091 --check 4.1-restore` | about 1 min |
| `4.2` | Library not found (task 4.2b). A real server on a temp folder: normal start (marker + `LibraryId` made), the library folder renamed away (503, the page says why at desktop and phone size, nothing created), renamed back (the open page leaves the message by itself, 3 s recheck), another library, a broken marker | `dotnet build` first; no login, no dev server | `... --server http://localhost:5091 --check 4.2` | about 1 min |
| `4.10` | Reset of the admin password on the server PC, Part A (task 4.10d): a real temp server (`4.10-`, its own `--ConfigFile`), admin `check-admin` + one member by invite; `reset-admin-password --pretend-administrator` as its own process with the passwords typed into its input: 1 while the server RUNS (exit 0, the admin's name, no password shown, the server kept running, the new password works at once, the old admin browser goes to Login within about 30 s, the member stays logged in, no library file changed, one line in `logs/admin-reset-*.log` without the password), 2 with the server stopped (a too short password is refused with the rule), 3 the library folder renamed away (exit 3, nothing made), 4 a damaged database (exit 4, not one byte changed), 5 without the switch from a pipe (exit 5, no UAC prompt). With `PL_SERVER_EXE` (the published exe) only the refusals run (the switch is not in a Release build). The installed program: check 4.1 Part B steps B12r and B13r (second PC only); the TYPED reset on an installed service is the owner's hand step (plan 4.10, section 7) | `dotnet build` first; no login, no dev server, no Administrator; never the machine config | `... --server http://localhost:5091 --check 4.10` | about 2 min |
| `4.9` | Finding the server (task 4.9c), Part A: a real server on a temp folder announces itself on the REAL home network and the check plays the phone. Setup mode, no account yet and "library not found": silent, also when asked; after the setup: only type, server id, port and address; a question is answered (to everybody, and straight back); Ctrl+C: goodbye; no PC name, user, server name or version in any packet. Windows may ask about the firewall: Cancel is fine. **Part C (task 4.9d, emulator only, refusals only):** the saved server goes away and pretend announcements lead to wrong networks, other server ids, broken entries, a flood and a server with another key; the saved address never changes, the pretend servers get nothing but the proof question, and the changed-key box shows. **Part B (task 4.9f, a real phone on the home Wi-Fi, the owner is at the PC):** see 7.4. `PL_CHECK_49_PARTS=A,B,C` picks parts; without it an emulator in `--device` means C, a real phone B, no device A | `dotnet build` first; A: this PC's network must be "Private" in Windows, no login; C: a running emulator, `PL_DEV_USER` / `PL_DEV_PASSWORD` for its own small server; no dev server, no Administrator; B: 7.4 | A: `... --server http://localhost:5091 --check 4.9`; C: add `--device emulator-5554`; B: add `--device <phone>` and set `PL_CHECK_49_OWNER_PRESENT=1` | A about 1.5 min; C about 4 min; B about 15 min |
| `4.6` | Family accounts, Part A: the admin's web pages (task 4.6e). Own small server (`4.6-`) with the admin `check-admin` and three members made by invites (the dev user with 3 photos, a clip and 1 trashed photo; `check-anna` with 2 photos; empty `check-ben`). Headless Chrome at 1280x800 and 390x844 (touch): the admin's top bar and redirects, the user list's numbers equal the uploads and the API, quota set / lower than used / removed, turn off (the member's open page goes to Login with the "turned off" words) and on, sign out, reset password, delete blocked / allowed, the report page holds no file name, the admin's token gets 403 for every photo address, a member sees "Page not found" on admin pages, the password page for a member and the admin; phone: cards, menus and dialogs inside the screen, controls at least 44 px, nothing sticks out. Since task 4.6f also the Invites page (the server gets `--PairingAddresses:0 http://127.0.0.1:5999`): no invite before the click, the QR read back with ZXing equals the API's link (starts with the setting's address and `/invite#v=1&id=`, no localhost, password or user name), a label, the countdown, the list ("Waiting, N minutes left", "Used by <name>", "Cancelled", "No label"), several open invites at once, Cancel from the list, a phone uses the invite and the page names the new member, a used or cancelled invite is refused, leaving the page cancels nothing, a member gets 403 on `admin/invites`, the `/invite` page needs no login and sends no secret; phone size: QR big enough, inside the screen, controls at least 44 px. Expiry of an invite is not waited for (invites live 60 minutes; the server and UI tests cover it). Since task 4.10b, LAST in Part A (it changes the admin's password): the admin's Password page has the Recovery code card (when made; a wrong current password makes none; the new code in 5 groups, "Done" waits for the box, then the code is gone), "Forgot password?" on the login page opens `/forgot-password` (both ways for the admin, "ask the admin" for the family, nothing sent before the form), a wrong code gets "The user name or the recovery code is not right.", the right code typed in small letters with spaces sets the password and shows a NEW code ("Go to login" waits for the box), the admin logs in with it, the used code is refused, the admin's OLD browser goes to Login, a member stays logged in; phone size: no sideways scroll, links at least 44 px, a second recovery with the newest code; the server log names each recovery and never holds a code or a password. Since task 5.4g: A8b "Phone connections" (names, "Encrypted" / "Not encrypted: update the app", the switch on, a plain phone keeps its login, localhost still opens, the switch off again), A8c the warning about a new security key can be closed (from a pretend answer; the real server is tested by `HttpsTests`), and B6b the same card at phone size | `dotnet build` first; `PL_DEV_USER` / `PL_DEV_PASSWORD` only to name the first member; the dev server does not need to run, `.devdata` is never opened | `... --server http://localhost:5091 --check 4.6` | about 2 min | **Part B (task 4.6g, the phone; `--device <serial>`, `PL_CHECK_46_PARTS=A,B` picks parts, a partial run is "NOT a formal run"):** its own server (prefix `4.6-`) holds ONLY the admin `check-admin`; the phone is linked with `adb reverse` (port 5999, invite links say `http://127.0.0.1:5999`) and "scans" invites through the Debug scan file. Steps B1 to B13: app 0.2 / code 4; scan an invite and the "Create your account" screen (server name, password rule, no code on the page); form mistakes send nothing; the server's own words for a refused name; create the account (role User, invite "Used by", one phone, no secrets in the app's files); a backup of 2 pictures lands only in the member's folder and the admin gets 403 on the timeline; scanning while logged in asks first, Cancel changes nothing, a used invite keeps the login; the admin on the phone gets the clear message and no device; used / expired / cancelled invites say why and what to do; turned off while open goes to Login with the "turned off" words and the right password gives the same words; "Change password" (wrong current password gets the server's words, the old password stops, other logins are signed out, the phone stays logged in, Back goes to Settings); sign out of all phones gives Login; clean-up puts the phone back.
| `5.1` | Select many photos, Part A (web, tasks 5.1e and 5.1f): since 2026-12-29 step 3 also does Shift+click on a selected photo (takes the range out) and then on one that is not (selects it again); own small server and library (`5.1-`, 110 made-up photos, 20 per page). Desktop 1280x800 with mouse and keys, phone size 390x844 with touch, text at 200 % on 320 px, and a pretend older server. Since task 5.1h also what a screen reader gets (Chrome's accessibility tree; Part B reads `uiautomator dump`). Checkbox, Shift+click over months that are not loaded, month header, keyboard, the question above 50, one request per delete, Undo, the place on the screen, server not reachable | `dotnet build` first; no login, no dev server | `... --server http://localhost:5091 --check 5.1` | about 2 min |
| `5.4` | HTTPS at home, Part A (task 5.4d), emulator only. H1 to H8, once with the REAL app 0.4.1 and once with 0.5.0 (the APKs of the GitHub releases): login and backup with the old app, the old app refused by the updated server ("Update the app", login kept, nothing sent), the new app installed over it (with a server whose HTTPS cannot run: nothing private goes plain), the move by itself, restart, HTTPS gone (no way back), the library copied to another folder, the copy without its key file. H9 to H13 with the Debug app: a typed address, the server at another port, a fake server with the right id, a QR code with the server's key and one with another key (H13), a download over HTTPS (H12), and downloads that are cut or whose app is killed (H14). A go-between writes down every plain request; after the move there must be none. `PL_CHECK_54_STEPS=debug`, `0.4.1` or `0.5.0` runs one slice (not a full run) | a running emulator, `dotnet build` first, `PL_DEV_USER` / `PL_DEV_PASSWORD`, the release key variables (Android installs the new app over the old one only with the same key), the old APKs in `.local\release-download-0.4.1` and `.local\release-0.5.0\download` | `... --server http://localhost:5091 --check 5.4 --device emulator-5554` | debug about 8 min, each old app about 12 min |
| `5.3` | Automatic backup (task 5.3), emulator only, once on Android 16 and once on Android 10 (there the app's page cannot run; the check does not need it). The jobs are the real ones, started early with `cmd jobscheduler run`. **Part A** (5.3c), J1 to J12: nothing before the first "Backup now"; the job backs up with the app closed; quiet when nothing is new or the server is off; never beside "Backup now"; 1 GB over several jobs; Doze and the "restricted" bucket; the new photo job by itself; app updated; phone restarted; the settings; at the end no file was sent twice, no login renewal was cut and there was no plain request. **Part B** (5.3d), R1 to R7: the reminder comes after 5 days (the Debug command `clock 5` moves only the reminder's clock), once per reason (server off, login ended, account turned off, no access to the photos); a real tap opens the Backup tab; a full backup removes it; without notifications the tab shows a box. `PL_CHECK_53_PARTS=A` or `B` runs one part, `PL_CHECK_53_STEPS=J3,J8` only those steps of Part A (not a formal run). It restarts the virtual phone and needs about 1.5 GB of room on it | a running emulator, `dotnet build` first, `PL_DEV_USER` / `PL_DEV_PASSWORD` | `... --server http://localhost:5091 --check 5.3 --device emulator-5554` | A about 30 min, B about 10 min |
| `5.1` Part B | Select many photos in the phone app (task 5.1g), since 2026-12-29 also steps 5b (a long-press drag that starts on a SELECTED photo takes the range out, back and forth in one drag, the last one out ends selection mode) and 6b (that drag while the page scrolls by itself at the edges); with a REAL finger (`adb shell input motionevent`): long press (one vibration, no click, no menu), tap, drag there and back, a month title, holding the finger at the bottom and top edge (speed, waiting for photos that are not loaded, the limit), the real Back key (question first, then the selection), Delete, Undo above the bottom bar, server off, a second finger (sent through the WebView's debug link), the Home key in the middle of a drag, another tab. Own small server over USB; its answers are made late on purpose; at most 80 items may be selected there. Runs instead of Part A when `--device` is given; `PL_CHECK_51_PARTS=A,B` runs both | one phone or emulator, unlocked, USB debugging; `dotnet build` first; no login, no dev server. The vibration is not judged on an emulator. At the end the phone is clean (logged out, no reverse link, Do Not Disturb and "stay awake" as before) | `... --server http://localhost:5091 --check 5.1 --device <serial>` | about 3 min |
| `emulator-start` / `emulator-stop` | Start / stop the emulator (5.3) | HAP enabled | see 5.3 | 20 to 90 s |
| `3.9-seed` / `3.9-unseed` / `3.9-proof` | Gate helpers: put the test library on the phone, take it away, read-only proof of counts and resumes | phone; `3.9-seed` and `3.9-proof` need `PL_GATE_PHOTOS` (no default); `3.9-proof` reads the gate server's logs from `PL_GATE_STORAGE` (default `.local\gate3\storage`) | see the task file `docs/tasks/3.9-phase-3-gate.md` | minutes |

(`...` means `dotnet run --project tools/PhotoLibrary.VisualChecks --`.)
The ColorOS Oppo refuses `wm size`, `wm density` and font scale, so check 3.R on the Oppo runs only P0 and P0L; the emulator
runs all pretend phones. The full detail of every step of every check is in `CLAUDE.md` (Commands) and in `docs/tasks/`.

**Check 3.3 needs `.devdata` next to `CLAUDE.md`.** In a git worktree make a folder link:
`cmd /c mklink /J .devdata <path to the real .devdata>` (it is git-ignored).

**Check 3.8, the backup notification after a run (since 2026-12-29):** the progress notification (id 3801, with its Stop button) goes away with the
foreground service, and the answer ("Backup complete", "Backup finished · …", "Backup ended") is a NEW notification, id 3802. Steps B1, B3 (Stop in the notification) and C3 (Android's time limit) read the answer under
3802 and check that 3801 is gone; step B7 (the run that ends with one "Not accepted" item, the owner's hand-test case) checks the same.

**Check 3.8, step B3 (Stop in the notification):** before B3 the check clears the app's own old notifications. On an **emulator** it also
hides Android's old "Download complete" notices (left by check 3.3) for one hour with `cmd notification snooze`; they come back by
themselves, nothing is deleted. On a real phone your own notices are left alone. While it looks for the Stop button the upload is slowed to
100 KB/s, so the backup is still running when Stop is tapped. Android 16 shows the backup notification folded (its Stop button is hidden):
the check finds the notification's own Expand arrow in the `uiautomator` dump and taps it first.

**Check 3.8, test files and Part D (since gate 3.9c, attempt 7):** every test file a step pushes to the phone is remembered; when a step
ends with an error, the check takes its files off the phone and the PC in a `finally` block (so the next steps never find leftovers that a
backup would send too). Part D no longer adds up the bytes of the whole port: it reads the **server's own log** for its file (found by its
length) and passes only when the file was started once, taken up again at an offset above 0 after the Wi-Fi came back, and no piece was
sent twice (`Phone/UploadLogReader.cs`). The total of the port is printed for information only. Nothing was loosened: the old rule allowed
24 MB of resend, the new one allows none.

**What the app says after a backup (since gate 3.9c):** "Backup complete" only when everything is on the server. When items are "Not
accepted" (the server refused them three times, or does not take their type), the Backup tab says "Backup finished · 1 item could not be
backed up" and the notification says "Backup finished". The backup's upload connection has no overall time limit: an upload piece is only
given up when no byte moves for 60 seconds, so a slow phone link still gets big files through. A cut connection or a timeout never counts as
one of the three tries; only the server refusing a file does.

**Check 3.3, zoom time (step A6l):** the check double-taps 3 different photos and prints, for each, how long it took until the sharp
original was on the picture, split into wait (the double tap itself), download (Wi-Fi, server and the app's file proxy) and decode, for
example `IMG_1.jpg: 1090 ms = wait 11 + download 876 (3.8 MB) + decode 203`. On a real phone it passes when the **median** of the three is at
most 1 second and **no single zoom takes more than 2 seconds**. On an emulator the times are only printed.

### 7.3 Check 4.1 Part B: the real installer, never on a PC with real family photos (task 4.1d)

Part B installs a real Windows service, so it **only runs with `PL_CHECK_41_OWNER_PRESENT=1`** (the owner is at the PC). Without it,
Part B prints "skipped: needs the owner" and the run is not a full gate run of task 4.1. When the check is not already running as
Administrator it starts itself again as Administrator (check `4.1-service`; never run that one by hand): Windows shows ONE UAC
prompt, click Yes. Its lines then appear with `B|` in front; the full text is `part-b.log` in the screenshot folder. In an
Administrator PowerShell there is no prompt and Part B runs in the same process.

1. Build first: `powershell -ExecutionPolicy Bypass -File deploy\windows\build-installer.ps1 -Publish`.
   Part B also needs `ffmpeg` and `ffprobe` on your PATH: they make the test videos (the service cannot see your PATH).
2. In PowerShell: `$env:PL_CHECK_41_OWNER_PRESENT = '1'`, then
   `dotnet run --project tools/PhotoLibrary.VisualChecks -- --server http://localhost:5091 --check 4.1`.

**Task 5.4h** added: the test installation uses `/PORT=5092 /HTTPSPORT=5093`; the ONE firewall rule holds both ports; **B10d** HTTPS on
5093 works under the service's own account and its certificate has the server's key; **B12** the same after the update; **B15a and B15** the real installer of 0.4.1 and then of 0.5.0 (from a
`.local\release-0.5.0`, checked against its SHA256SUMS.txt) with its own library and one photo, then the new installer over it: the config file stays byte for byte, the rule gets the second port
(the default 5443, so that port must be free), HTTPS answers with the same key; **B16** a library copied with the README's `robocopy` line keeps its key; **B17** the uninstall takes everything away.
Also: **B10d** a login over plain HTTP from the PC's network address is refused with 503, and Windows keeps exactly one copy of the server key in the service's profile
(1 while it runs, 0 after a clean stop, 1 after a restart, still 1 after the kill of B11, at most 1 after the update of B15).

It refuses to start next to a real installation (a `PhotoLibrary` service, `%ProgramFiles%\PhotoLibrary`, a firewall rule
`PhotoLibrary`, `%ProgramData%\PhotoLibrary\config.json`, an "Installed apps" entry, or something on port 5092; since 4.5c also a `PhotoLibraryHome` folder at the root of any drive and anything on port 5090, the owner's real server). It uses port
**5092** (never the dev server's 5080) and a temp library in `.local\PhotoLibrary.VisualChecks\4.1-<id>`. Steps: silent install `/PORT=5092`; Automatic (Delayed Start), `NT SERVICE\PhotoLibrary` (also read from
the running process), recovery 5 s / 60 s / 60 s with a reset after 1 hour, failure flag, SID type; Event Log source; ONE firewall
rule, Private only, TCP 5092, the installed exe, and ONE rule `PhotoLibrary discovery`, Private and local subnet only, UDP 5353 (both also after the update, and gone after the uninstall); the config file with the port, and Modify rights on its folder; the start-up
log; the web app on 5092; a normal `sc stop` does NOT restart it; the wizard's storage step: the service stops with exit code 3
and comes back by itself after about 5 s, the wizard goes on (the rest of the wizard is done too); **videos (4.8d)**: a member uploads an
H.264 MP4, an HEVC MOV and a photo, all get their pictures, the thumbnail files belong to the service's account and the library log names
`ffmpeg\ffmpeg.exe` in the program folder; **finding the server (4.9c)**: `sc stop` says goodbye on the home network, `sc start` announces the service (type, id, port, address only),
its key file cannot be read by the Administrator check; `taskkill /F`: it comes back
by itself (the second failure within the hour, so after about 60 s); **the Start menu entry of the admin password reset (4.10e, steps B12r and B13r)**: after the update, "PhotoLibrary  Reset the admin password" points at the installed exe with `reset-admin-password`, the installed reset refuses a password from a pipe even as Administrator (nothing changes, the service keeps running), and the uninstall removes the entry (the TYPED reset on the installed service is a hand step, plan 4.10 section 7); **update over an install without FFmpeg**: the service is stopped, the
`ffmpeg` folder deleted (like 0.2.1), two new videos stay waiting; then upgrade = the installer again WITHOUT `/PORT`: the waiting videos get
their pictures by themselves, the config
file byte for byte the same, still 5092, the same library, the admin can log in; uninstall: service, rule, Event Log source,
"Installed apps" entry and program folder (with FFmpeg) gone, config file and library kept (originals and thumbnails byte for byte), no
rights left for the service account, and **the service's Windows profile gone or marked for the next restart** (the check says which).

**Before you run Part B on a PC that already has `%SystemRoot%\ServiceProfiles\PhotoLibrary`** (from an earlier check): the uninstall at the end
removes that profile. Claude Code asks the owner first. If Windows still uses the profile, it goes away at the next restart (the check says so).

### 7.3a Parts B of 4.1 and 4.9 on a PC with an installed server: the one-run switch (task 5.4h)

Both refuse next to an installed server. **Only the owner** allows it, for one day, and only while that server holds test photos (CLAUDE.md, "The laptop's server"):

```
$env:PL_CHECK_OVER_INSTALLED_SERVER = Get-Date -Format 'yyyy-MM-dd'
$env:PL_CHECK_41_OWNER_PRESENT = '1'
dotnet run --project tools/PhotoLibrary.VisualChecks -- --server http://localhost:5091 --check 4.1
```

The value is a date on purpose: a variable that was forgotten does nothing the next day. One Administrator prompt: click Yes.

How check 4.1 puts the installed server back (`VisualChecks/Windows/InstalledServer.cs`):

1. It looks for the installer of the **same version** in `.local\release-*` and checks it against its SHA256SUMS.txt. Not there: it refuses, and nothing is changed.
2. It writes down the version, the program's SHA-256, the service's settings, the firewall rules, the config file's SHA-256, the server id and every original and thumbnail
   (name, size, time), the server key's SHA-256, and copies the config file (`.local\installed-server`). It stops the service and makes a **copy that stays**: `.local\installed-server-copy\<date and time>` with config.json, the database and the
   server key (the key copy keeps its rights: only the service can read it). Delete old copies by hand when you do not need them; they hold password hashes and the key.
3. It uninstalls that server (this keeps the library and the config file) and renames `%ProgramData%\PhotoLibrary` to `PhotoLibrary.before-check-4.1`. The server is off from here.
4. Part B runs as on an empty PC, with its own library in `.local`.
5. **Always, also after a failure:** the folder gets its name back, the old installer runs again without `/PORT`, and everything of step 2 is read again and compared. A difference FAILS the check (step B18) and the
   notes stay. The library folder is only listed: never written, moved or opened.

Cut off in the middle (power, a killed window): run `--check 4.1-restore`, one prompt. Until then 4.1 Part B does not start again. By hand: give the folder its name back and run the old installer.

Check 4.9 Part B with the same switch leaves the installed server running and untouched; at the end version, config, service and firewall rules must be as before. The PC's address
changes for some minutes, so phones do not reach that server then.

### 7.4 Check 4.9 Part B: this PC's address really changes (task 4.9f)

A real phone on the home Wi-Fi must find its server again by itself. Run it only with the owner at the PC, and **never on a PC with real family photos**. The helper refuses next to any
installation, unless the owner set the one-run switch (7.3a).

```
$env:PL_CHECK_49_OWNER_PRESENT = "1"
dotnet run --project tools/PhotoLibrary.VisualChecks -- --server http://localhost:5091 --check 4.9 --device <serial>
```

Needed: `dotnet build` first; ports 5080, 5081, 5480 and 5481 free (stop the dev server). The check's server uses HTTPS on the port 400 above its plain port, and the phone types the plain address and moves over by itself; `PL_DEV_USER` / `PL_DEV_PASSWORD`;
this PC gets its address from the router (DHCP), and Windows calls the network Private. The Debug app is installed new: use only a test phone.

- **One Administrator prompt.** `Windows/change-address.ps1` adds two firewall rules named `PhotoLibrary check 4.9 discovery` (UDP 5353 and TCP, for the
  Debug server program only, Private networks, local subnet) and later gives this PC another free address of the same network. It puts the address back to DHCP and
  removes the rules in every case, also when the check is killed. The last lines of the check say whether the PC is as before.
- Steps: B1 login; B2 the server moves to another port in the middle of a backup; B3 it moves while the app is closed; B4 the PC's IP address
  changes, and changes back in the middle of a backup; B5 battery (searches and the `MulticastLock`); B6 three fakes on the real network (another id; the copied id without an encrypted port; the copied id with another key): none gets any request.
- Console: exactly the line `Failed to load resource: the server responded with a status of 502 (Cannot reach the server)` is allowed, and only from
  the moment the check stops the server until it answers again where the phone looks for it. Its times are printed. Any other line fails, and this
  line fails at any other time (also in B4, where the address changes but no server is stopped).
- By hand, only if the check could not put the address back: Windows Settings, Network & internet, the adapter, IP assignment: "Automatic (DHCP)";
  as Administrator: `Remove-NetFirewallRule -DisplayName "PhotoLibrary check 4.9 discovery"`.

At the end it always puts the PC back (also after a failure): uninstall if needed, temp library deleted,
`%ProgramData%\PhotoLibrary` deleted only if it did not exist before, an Event Log source that was there before is put back
with the same values; then the PC is compared with the state before. The setup logs (`install.log`, `upgrade.log`,
`uninstall.log`) and the service's start-up log (`service-startup-<date>.log`) are copied to the screenshot folder.

### 7.2 The "checks per step" rule (from `CLAUDE.md`)

- In the **middle** sub-steps of a task: run `dotnet test` plus **only the one visual check closest to what you changed**.
- In the **last** sub-step of a task: run **all** checks the task's code could affect, once, as the final gate.
- Run check 2.4 (Release smoothness) **only** in the last sub-step, and **only** if grid or scroll code changed.
- Changed what can be seen in a browser? After `dotnet test` passes, look at it in the browser, read the console for errors,
  take screenshots.

---

## 8. The Release build

A Release build is the app a family phone gets. It must be signed with the **release key**, always the same one. If the key
or its password is lost, the app can never be updated on the family phones (everyone would have to uninstall it and lose
the backup list and permissions).

### 8.1 Set the signing variables safely (every time)

Option A (recommended): set them only for this PowerShell window, so nothing is stored. The password is typed hidden and never
appears in the command line, the history or a file.

```powershell
$env:PL_ANDROID_KEYSTORE = '<your key folder>\photolibrary-release.keystore'
$secure = Read-Host -AsSecureString "Key password"
$env:PL_ANDROID_KEYSTORE_PASSWORD = [System.Net.NetworkCredential]::new('', $secure).Password
```

When you are done, clear them:

```powershell
Remove-Item Env:PL_ANDROID_KEYSTORE_PASSWORD
Remove-Item Env:PL_ANDROID_KEYSTORE
```

Option B: keep them as Windows user variables. Handy, but the password is then stored in your Windows profile.
Choose one and be consistent. Without `PL_ANDROID_KEYSTORE` a Release build is signed with the **debug key** (it still builds,
but it is not a real release). With the file set but no password the build **fails loudly** on purpose.

Never: type the password in a command, write it in a file, a script, a commit message or a chat.

### 8.2 Raise the version code

Open `src/PhotoLibrary.Mobile/PhotoLibrary.Mobile.csproj` and raise `<ApplicationVersion>` by one (it is a whole number; now 11).
Android only installs a higher number and never lets it go down (a test fails if it goes below 6). Change
`<ApplicationDisplayVersion>` (the text people see, now `0.2`) when you want. Never change `<ApplicationId>`
(`com.suhel.photos`): a new id is a new app.

### 8.3 Build the signed APK

```powershell
dotnet build src/PhotoLibrary.Mobile -c Release -p:AndroidPackageFormat=apk
```

You should see the line `Release build: signed with the release key file named by PL_ANDROID_KEYSTORE (alias photolibrary).`,
then `Build succeeded.` and `0 Warning(s)`. (If you do not see the "signed with the release key" line, the variables are not set.)
The file to give out is:

```
src\PhotoLibrary.Mobile\bin\Release\net10.0-android\com.suhel.photos-Signed.apk
```

(The other `.apk` files next to it are not the one.)

### 8.4 Check the signature and the version

```powershell
$apk = "$PWD\src\PhotoLibrary.Mobile\bin\Release\net10.0-android\com.suhel.photos-Signed.apk"
$bt  = "$env:ANDROID_HOME\build-tools\36.0.0"
& "$bt\apksigner.bat" verify --print-certs $apk | Select-String "Signer #1 certificate SHA-256"
& "$bt\aapt2.exe" dump badging $apk | Select-String "^package:"
& "$env:JAVA_HOME\bin\keytool.exe" -list -v -keystore $env:PL_ANDROID_KEYSTORE -storepass:env PL_ANDROID_KEYSTORE_PASSWORD | Select-String "SHA256:"
```

You should see: the APK's certificate SHA-256 equal to the key's `SHA256:` (the same digits, one with colons), and
`package: name='com.suhel.photos' versionCode='<your new number>'`. (`-storepass:env` makes keytool read the password from the
variable, so it is never typed or printed.)

### 8.5 Make and back up the key (once)

```powershell
$keys = '<your key folder>'   # outside the repo
New-Item -ItemType Directory -Force $keys
& "$env:JAVA_HOME\bin\keytool.exe" -genkeypair -v -keystore "$keys\photolibrary-release.keystore" -alias photolibrary -keyalg RSA -keysize 4096 -validity 10000
```

keytool **asks** for the password and your name fields. (`-validity 10000` is about 27 years.) Then:

- Keep **two copies of the `.keystore` file off the laptop**: one on a USB stick, one in Google Drive (or another safe cloud).
- Keep the **password** in a password manager or on paper at home, never next to an unprotected copy of the key.
- Write the key's SHA-256 down with the backups (8.4 shows it).
- The key lives in your key folder, **outside the repo** (`PL_ANDROID_KEYSTORE` names the file). `.gitignore` also blocks `*.keystore` and `*.jks` as a safety net.
  Never commit it (section 12).

### 8.6 Releasing a version for a USB stick (task 4.4b)

One script makes everything a family PC and phone need: the Windows installer, the signed APK, the README and the checksums.
The folder is copied to a USB stick, and since 0.3.0 it is also published on GitHub (8.7; this replaces the owner's old answer Q7).

1. **Raise the numbers** (all three, in one commit with your changes):
   - `<Version>` in `Directory.Build.props` (`0.1.0` → for example `0.1.1`): the installer file name, `server/info`.
   - `<ApplicationDisplayVersion>` in `src/PhotoLibrary.Mobile/PhotoLibrary.Mobile.csproj`: must be the first two numbers of
     `Version` (`0.1`). The script refuses a different one.
   - `<ApplicationVersion>` in the same file (8.2): a whole number, **higher than the one of every earlier release**.
2. **Commit** everything (the script warns if the working tree is not clean). Set the signing variables (8.1) and the dev
   login `PL_DEV_USER` / `PL_DEV_PASSWORD` (3.4; the gate of step 2b needs it). Close anything that locks the Android build
   (Visual Studio, a running emulator build) and stop any running visual check (only one check runs at a time). Google
   Chrome must be installed. No Administrator rights are needed.
3. **Run it** (about 10 to 15 minutes: the Android build, about 4 minutes for check 4.6 Part A and about 1 for check 4.1 Part A):

   ```powershell
   powershell -ExecutionPolicy Bypass -File deploy\windows\build-release.ps1
   ```

   `-CheckOnly` runs only the checks of step 1 below (a few seconds, no build).

   What it does, in this order, and stops with the words `RELEASE STOPPED: ...` at the first problem:
   1. **Checks before any build:** `PL_ANDROID_KEYSTORE` and `PL_ANDROID_KEYSTORE_PASSWORD` are set and the file exists
      (it never prints, asks for or writes the password); the key file's SHA-256 fingerprint is the release key's
      (`F3:F6:67:70:AA:88:CB:20:...:53:75:01`, written in the script; this is public, not a secret); `Version` is `x.y.z`;
      `ApplicationDisplayVersion` is `x.y`; `ApplicationVersion` is a whole number; and, when git tags `v<version>` of
      earlier releases exist, the code is **higher** than theirs (or equal to the tag of the same version: a rebuild);
      `PL_DEV_USER` and `PL_DEV_PASSWORD` are set.
   2. `publish.ps1` (3.3b; it stops when the web app is trimmed or a developer-only file is left, for example `config.development.json`: `assert-no-dev-files.ps1`, which `build-installer.ps1` runs too), then **the gate (2b): check 4.6 Part A on the published
      exe** (`PL_SERVER_EXE` = `artifacts\windows\server\PhotoLibrary.Server.exe`, `PL_CHECK_46_PARTS=A`; its own small temp
      server on this computer only, headless Chrome; both variables are put back after). Any failed step stops the release
      ("Check 4.6 Part A failed on the published server"; screenshots in `.local\shots\4.6`). Then **check 4.1 Part A** on the published exe (never Part B: the owner variable is emptied;
      it needs `ffmpeg` and `ffprobe` on the PATH). Then `build-installer.ps1`
      (3.3c). The installer is only built, never run.
   3. `dotnet build src/PhotoLibrary.Mobile -c Release -p:AndroidPackageFormat=apk` (an old APK file is deleted first, so an
      old one can never be copied).
   4. **The APK is checked:** `apksigner verify` is valid, exactly one signer and its SHA-256 equals the release key's (the
      debug key would also build, so this is the real guard); `aapt2` says package `com.suhel.photos`, the version code and
      version name of the project.
   5. Copies the installer, `com.suhel.photos-Signed.apk` and `README.md` into `artifacts\release\<version>` (the folder is
      made new each time; `artifacts\` is git-ignored) and writes `SHA256SUMS.txt` (`<hash>  <file name>`, one line per file,
      the same format as `sha256sum`), then prints the file list and the checksums.
   It installs nothing on a phone and does not touch `.devdata`, the gate library, an installed server or the real
   `%ProgramData%` config.
4. **Look at the folder:** three files + `SHA256SUMS.txt`, the sizes look right (installer about 86 MB, APK about 35 MB).
5. **Tag it** (this is what the script's version-code rule reads next time):
   `git tag v<version>` (and `git push origin v<version>` when you use a remote).
6. **Copy the folder's four files to the USB stick.**
7. **On the family PC, check the files** before running the installer (PowerShell, in the stick's folder):

   ```powershell
   Get-FileHash .\PhotoLibrary-Setup-<version>.exe, .\com.suhel.photos-Signed.apk -Algorithm SHA256 | Format-Table Hash, Path
   Get-Content .\SHA256SUMS.txt
   ```

   Each hash must equal the one in `SHA256SUMS.txt` for the same file name (`Get-FileHash` prints capital letters, the file
   has small letters: it is the same number). If one differs, copy the stick again; do not install.
8. The phone steps are those of section 9 (and the README). Test on a development phone with section 5, never with
   `-t:Install` on a family phone.

Check 4.1 Part B (the real installer on a PC) can be run on the built installer with the owner present (section 7.3).

### 8.7 Publishing on GitHub Releases

**Rule: publish as a pre-release, then mark it final after testing.** The repository is public: everybody can download the files.

1. The release is built, checked and tagged (8.6), and the tag is pushed.
2. **Look for secrets and personal data** in the installer's files (`artifacts\windows\server`) and in the unpacked APK: no signing key, password,
   token, e-mail address or user-profile path. The programs inside the APK are compressed: unpack them before you search. Look at the certificate
   too (`apksigner verify --print-certs`): everybody can read the name and the place in it.
3. Zip `NOTICE.txt`, `licenses\` and `source\` of `artifacts\windows\server\ffmpeg` as `FFmpeg-<version>-source-and-licences.zip`.
4. The GitHub CLI lives in `.local\tools\gh` (git-ignored; check its SHA-256 after the download). Keep its login there too, in this window only:

   ```powershell
   $env:GH_CONFIG_DIR = "$PWD\.local\tools\gh\config"
   .\.local\tools\gh\bin\gh.exe auth login --hostname github.com --git-protocol https --web --insecure-storage
   ```

   `--insecure-storage` keeps the login as a plain file in that folder, not in Windows. So log out when you are done, **exactly like this**:

   ```powershell
   $env:GIT_CONFIG_PARAMETERS = "'credential.helper='"
   .\.local\tools\gh\bin\gh.exe auth logout --hostname github.com
   Remove-Item Env:GIT_CONFIG_PARAMETERS
   ```

   **Why the extra lines:** `gh auth logout` also deletes **Git's own** GitHub login from the Windows Credential Manager (it runs `git credential
   reject`), whatever you answered to "Authenticate Git?". It happened after release 0.3.0: the next `git push` waited for a sign-in window. The
   variable hides the Credential Manager from Git in this window only, so gh cannot delete anything there (tested with `GIT_TRACE=1`).
   If Git's login is gone anyway: `git credential-manager github login --device --no-ui` shows a one-time code for https://github.com/login/device.
5. Publish as a pre-release: `gh release create v<version> <files> --verify-tag --prerelease --title "PhotoLibrary <version> (test version)" --notes-file <notes>`.
   Files: installer, APK, `README.md`, `SHA256SUMS.txt`, the FFmpeg zip.
6. Download the files again and compare their checksums with `SHA256SUMS.txt`.
7. **Test it** on the family PC and the phones. Only then mark it final: `gh release edit v<version> --prerelease=false --latest`. If the test finds a
   problem, leave it as a pre-release and publish a new version. Never replace the files of a published version.

---

## 9. Giving an update to a family phone

1. Raise the version code, build the signed APK, check the signature (8.2 to 8.4).
2. Send the file `com.suhel.photos-Signed.apk` to the phone: a Google Drive link, a USB cable (copy into Downloads), or a
   messaging app. Some apps rename or block `.apk` files; a cable or Drive is the safest.
3. On the phone: open the file (from Files or Downloads). The first time, Android says the app is not allowed to install
   unknown apps: tap **Settings** in that message, switch on **Allow from this source** for the app you opened the file
   with (Files, Chrome or Drive), go back, and tap **Install**. The menu is called "Install unknown apps" (Settings, Apps,
   Special app access); the wording differs a little on each phone.
4. Tap **Install** ("Update" if it asks). Open the app.

You should see the app open on Photos, still logged in, with the same Backup tab counts. **An update keeps the data**: the
login, the backup list and the permissions stay. This was tested (task 3.9b): `adb install -r` of version code 2 over version
code 1 kept the first-install time, the permissions, the login, and the Backup tab counts, and the server saw no new login.
Opening the APK on the phone does the same as `adb install -r`.

From the PC, with a phone on a cable: `& "$env:ANDROID_HOME\platform-tools\adb.exe" install -r $apk` (add `-s <serial>`).

> **NEVER use `-t:Install` (or `-t:Run`) on a family phone.** A Release build is an app bundle, and its install step
> **uninstalls the app first** (`adb uninstall -k`, and if that fails a full `cmd package uninstall`): the permissions are
> reset and the data can be wiped. `-t:Install` is only for development phones.

Never use a phone with a different signing key: Android refuses the update ("App not installed"). That is why the key must
never change (section 8). Also known: Google plans "developer verification" for sideloaded apps (2027); see the known gaps
in `docs/tasks/3.9-phase-3-gate.md`.

---

## 10. (removed)

The Phase 3 gate server and its `start-gate-server.cmd` were removed after gate 4.5 (task 4.5c). The numbers of the sections below stay as they are.

---

## 11. Troubleshooting

### 11.1 Long-path build errors (Android)

Symptoms: `APT2261`, `APT2098`, or "path too long" while building `PhotoLibrary.Mobile`. Windows long paths are on, but the
Android resource tool (`aapt2`) still has a limit. Fix: build from a short folder. The main checkout
(for example `<drive>:\Workspace\PhotoLibraryDev`) is fine; a long worktree folder is not. Make a short link and build from it:

```powershell
$pl = "$((Get-Location).Drive.Name):\pl"   # a short folder at the root of the same drive
cmd /c mklink /J $pl "$PWD\.claude\worktrees\<name>"
cd $pl
```

(In a worktree also link `.devdata`: `cmd /c mklink /J .devdata <real .devdata>`.)

### 11.2 Locked DLLs ("being used by another process")

A running server, a running check, or the IDE holds the DLL. Stop the dev server (Ctrl+C; or 3.2 for a stuck one),
close the check (Ctrl+C), then build again. `dotnet build-server shutdown` also frees build servers that hold files.

### 11.3 NuGet security warnings (fix, do not hide)

Warnings are errors in this repo, so a `NU1901` to `NU1904` message ("package X has a known vulnerability") fails the
build. **Fix it, do not silence it:** raise that package to the fixed version in `Directory.Packages.props` (the one place
for all versions), then:

```powershell
dotnet restore
dotnet build
dotnet test
```

Read the advisory link in the message to pick the right version. Never add `NoWarn`, never turn `NuGetAudit` off.

### 11.4 `adb` does not see the phone

Go through this list, in order:

1. `& "$env:ANDROID_HOME\platform-tools\adb.exe" devices` shows nothing: the cable (use a data cable, not a charge-only one),
   another USB port, USB mode = File transfer, USB debugging on (5.2).
2. `unauthorized`: unlock the phone and accept the prompt; or Revoke USB debugging authorizations and replug.
3. `offline` or the list hangs: restart adb: `adb kill-server`, then `adb start-server` (full path as above), replug.
4. Still nothing: install the phone maker's USB driver (Windows Update usually has it), try `adb devices` again.
5. Two devices connected and a command says "more than one device": name one: `-s <serial>`, `$env:ANDROID_SERIAL`, or
   `--device <serial>`.

### 11.5 A stuck emulator

```powershell
dotnet run --project tools/PhotoLibrary.VisualChecks -- --server http://localhost:5091 --check emulator-stop
```

If it does not end: `& "$env:ANDROID_HOME\platform-tools\adb.exe" -s emulator-5554 emu kill`, then
`Get-Process | Where-Object { $_.ProcessName -match 'qemu-system|emulator' } | Stop-Process` **(changes things)**, wait about 20 s,
and start it cold: `$env:PL_EMULATOR_COLD = '1'` then `emulator-start` (5.3). A black or half-drawn screen, or "System UI isn't
responding", also means: stop it and start it cold. Never start a new emulator while the old programs are still running.

### 11.6 Old browser data on `localhost:5080`

Symptoms: the page says "Cannot reach the server" or shows the wrong app although the server is fine. The browser keeps site
data (for example the service worker or storage from the dev app) for the same address `localhost:5080`, and another server and the
dev server share it. Fix: Chrome, open `http://localhost:5080`, press F12, tab **Application**, **Storage**, **Clear site data**,
then reload with Ctrl+F5. (Or Settings, Privacy, Site settings, "View permissions and data stored across sites", search
`localhost`, delete.)

### 11.7 Other quick ones

- "Address already in use" / port 5080 busy: something already runs there (3.2).
- A test or check fails and you suspect the server is not the one you think: `Invoke-RestMethod http://localhost:5080/api/v1/server/info` shows its name and `serverId`.
- **The Server tests need about 8 GB of memory in one run** (measured 2026-12-28). Do not run them next to a visual check. When Windows says "low virtual memory" (event 2004 in the System log),
  they hang or fail by timeout and Chrome crashes ("Target crashed", `ERR_INSUFFICIENT_RESOURCES`): run them in parts with `--filter "FullyQualifiedName~PhotoLibrary.Server.Tests.Family."` and so on, and count that all ran.
- `dotnet test` of the VisualChecks tests is just unit tests of the check tool, not the visual checks themselves. One class,
  `PageProbeScriptTests`, runs the measuring script of 3.R / 3.R-web in headless **Chrome** (the installed Google Chrome, like the
  checks): it needs Chrome on the PC.
- A phone check prints `adb said "daemon not running" for: adb ...; tried once more`: adb's client could not reach the adb server on
  this PC for a moment. The check runs that one command once more (gate 3.9c rule); a second "daemon not running" stops the check. If it
  happens often, run `adb kill-server` and `adb start-server` between checks (never during one).
- The server log has `responded 499`: the client gave up before the answer (its time limit, a closed tab). That is not a server error.
  A real server error is always TWO lines: `[ERR] Unhandled error in GET /api/...: answered 500` with the exception (type, message,
  `at ...` lines) under it, and the request line `[ERR] HTTP GET ... responded 500`. A 500 without the first line should no longer
  happen: report it.
- After a killed check 3.R the phone may still be in a pretend size: run `--check 3.R-restore --device <serial>`.

---

## 12. Git

The daily routine, from the repo folder:

```powershell
git status                      # what changed (the files in red/green)
git diff                        # read your changes before you commit
git add <the files you changed> # or: git add -A, after reading git status
git commit -F message.txt       # see the note below
git push origin main            # share it
git log -3 --oneline            # confirm your commit is on top
```

**Commit messages in PowerShell:** a message with double quotes breaks `-m "..."`. Write the message in a text file and use
`git commit -F <file>` (save the file as UTF-8 **without** a BOM, for example in VS Code, or the subject gets an invisible
character). Delete the message file afterwards. One task, one commit: keep changes small, then stop and review.

Before every commit: `dotnet build` (0 warnings) and `dotnet test` (all pass).

**Never commit:**

- **Keys and secrets**: `*.keystore`, `*.jks`, passwords, tokens, `.env`. They live outside the repo (your key folder).
  Look before you add: `git status` must not list any of them. If you ever commit one by mistake, **do not just delete it in a
  new commit**: it is still in the history. Stop, treat the key/password as leaked, and change it.
- **`.devdata/`** (your dev library, database and logs), `bin/`, `obj/`, `.vs/`, build outputs. They are in `.gitignore`.
- Anything from `.local\` (gate data, temp copies, screenshots) or your photo test folders.

Check that nothing secret is tracked: `git ls-files | Select-String "keystore|\.jks|\.env|\.devdata"` should print nothing
that is a key or a data folder (source files such as `SigningKeyStore.cs` are fine: they are code, not keys).

When a command, setup step or check changes, update this guide in the same commit (see `CLAUDE.md`).
