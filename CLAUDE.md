# CLAUDE.md

Guidance for working in this repository. Keep it in sync with the code: update it whenever architecture, interfaces or conventions change.

## What MatBiz Desktop is

The **desktop client of MatBiz** (the modular ERP, repository [MatBiz](https://github.com/Real-TTX/MatBiz)) for **Windows and macOS**. The server is the
truth: it holds the data, the rules and the documents (PDF, e-invoice); this program shows them and will keep a cache on the computer. The plan and its packages
(`D-01` … `D-11`) are in the main repository under `docs/rebuild`.

**State: the scaffold (package D-01).** The program starts, installs and updates itself, checks itself and draws its windows as pictures. It shows a start page
("Noch kein Server verbunden."), the settings and About, and no data yet. The connection to a server is package D-02, the cache D-03, the menu of modules and "Heute" D-04.

Stack: **.NET 10**, C#, **Avalonia 11.3** with **MatDesktop** (the desktop toolkit of MatDesign), SQLite (Microsoft.Data.Sqlite), and the packages `MatBiz.Domain`
and `MatBiz.Contracts` of the main repository. The scaffold (setup, updates, autostart, tray, self test, snapshots, CI) is the one of the owner's other desktop
apps; the app follows MatDesign's rules DESK, TRAY and SETUP (`docs/DESKTOP.md` there).

The product is called **MatBiz** everywhere; "MatBiz Desktop" stands only in About (Matthix.Apps `docs/NAMING.md`).

## Build / run / test

- `dotnet build MatBiz.slnx` – expected: 0 warnings, 0 errors. On Windows the projects target `net10.0-windows10.0.19041.0`, elsewhere `net10.0`
  (`DesktopTargetFramework` in `Directory.Build.props`).
- **Packages**: `MatBiz.Domain` and `MatBiz.Contracts` (`MatBizDomainVersion`, `MatBizContractsVersion` in `Directory.Build.props`) and the `MatBill.Domain` they build
  on come from GitHub Packages (`nuget.config`). `NUGET_AUTH_TOKEN` must hold a token with `read:packages`. Without one: pack them from the main repository into a folder and restore
  with a config of your own outside this repository (`-p:RestoreConfigFile=<file>`); never change `nuget.config` for that.
- `dotnet test MatBiz.slnx`:
  - `tests/MatBiz.Tests` (no UI): `PlatformTests` (install options, autostart, setup, macOS bundle, updates from the launcher), `UpdateChannelTests` (checksum, a package that was
    replaced meanwhile, an installation that failed), `StorageTests` (settings, database, device key), `ProblemReportTests`, `WorkflowTests` (who may write in the CI).
  - `tests/MatBiz.UiTests`: the UI rendered headless. `WindowTests` (first start, menu and keys, the tray option off and on, resetting, the setup's options, every page light and
    dark and in the smallest window (960 × 600; `MATBIZ_SCREENSHOTS=<folder>` keeps those pictures), About, the name rule, no colour of its own, the copy of MatDesktop unchanged), `TitleBarTests`, `UpdateTests` (the page and the check in the background), `LanguageTests` (no German text in the English program). Every UI test ends
    with no exception a handler threw on the dispatcher (`TestApp.LateErrors`): the end of its `TestData` checks it.
  - What only macOS can do (Security.framework, `access`, the update script) is a thin call; what its answers mean is a pure function every system tests.
  - Tests never touch real data, the Keychain, the registry (but a key of their own) or LaunchAgents (`TestData`).
- **Snapshots**: `dotnet run --project src/MatBiz -- --snapshot docs/images [--language en]` draws every window headless, light and dark: clock 14.12.2026 09:47,
  version 0.1.0, channel nightly, computer ANNA-PC. A new page goes into `Snapshot.cs` (`FileNames` and `RenderMainWindow`). Look at the pictures after a change of the UI.
- `MatBiz.exe --self-test <report>` checks the published (trimmed) program: JSON, SQLite, the DTOs of MatBiz.Contracts, install options, token store, shortcut (COM), every window. CI runs
  it after every Windows publish. `--headless` behind it runs it without a window on the screen: use that on a computer somebody works at.
- **Texts: German and English.** Every text a person reads is a pair, German first: `T("Speichern", "Save")`, `F("Version {0} ist verfügbar", "Version {0} is available", v)` in `src/MatBiz`
  (`MatDesktop.MatLanguage`) and in `src/MatBiz.Core` (`CoreLanguage`), `{mat:T Speichern, Save}` in AXAML (quotes around a text with a comma or an apostrophe). The system decides, the
  setting Sprache/Language overrides it at the next start. Texts are short: one sentence and a button; German says "du". Code, comments and commits are English.
- **MatDesktop** (`src/MatBiz/MatDesktop/`) is a COPY from MatDesign: never edit it here (a test compares the hashes of `matdesktop.version`). Change it there and copy it again:
  `node ../MatDesign/tools/matdesktop-copy.js src/MatBiz`.
- **Icons**: `branding/icon.svg` and `icon-bleed.svg` are copies of the main repository (Matthix.Apps `docs/ICONS.md`); this client draws none of its own.
  `cd tools && npm install && npm run icons` renders them into `branding/png` and `src/MatBiz/Assets`, on Windows with Playwright's headless shell (never Edge or Chrome).
- `MATBIZ_DATA_DIR=<folder>` runs an instance of its own with its own data.
- `scripts/package-macos.sh` builds `MatBiz.app`, the update zip and the dmg (macOS only, signed ad hoc).

## Map

```
src/MatBiz.Core       (no UI) models, business layer (static classes), infrastructure, native code
  installer.json       what the setup offers and its defaults; embedded, and written into the update manifest as "installer"
  Models/              AppSettings (this computer only), InstallerConfig, BusinessException(message, field)
  Infrastructure/      AppInfo (names, version, channel; Pin for tests and snapshots), AppPaths (data folder, matbiz.db, logs), AppClock, SettingsStore (settings.json),
                       TokenStore (DPAPI / Keychain: MacKeychain, KeychainAnswer), Log, ProblemReports, CoreLanguage
  Business/            SettingsService (the only way to change a setting), Database (the connection of matbiz.db and the lock around it), UpdateService (manifest
                       matbiz-update.json of the channel, download, hash, install; a build whose installation failed is not installed automatically again), InstallService + InstallerOptions (Windows setup), MacAppBundle (macOS update),
                       AutostartService (Run key / LaunchAgent), AccessPolicy (policy DisableUpdates), LauncherLink (updates come from MatLauncher when it installed MatBiz)
  Platform/            WindowActivation, FileSystemActions, StorageException, Windows/ (ShellLink, EnvironmentChange), Mac/ (ObjC, MacTrash)
src/MatBiz            the app (Avalonia)
  Program, App         start, one instance, setup, tray, language, theme (the accent #17b0a7 stands only in the call of MatTheme.Install)
  MainWindow           title bar, menu (MatDesktop's MatNav) and the page; Esc goes back
  Pages/               StartPage, SettingsPage (tabs Allgemein, Updates, Erweitert), AboutPage
  Controls/, Dialogs/  PageFrame, InfoBar, ActionBar, FormFields, FormErrors, IconLabel, Spinner, Formats; ConfirmDialog, ProblemReportDialog
  Setup/, Tray/        MatBizSetup (the program is its own setup), TrayIcon; TrayBehavior ("Anwendung ins Tray minimieren", off by default)
  UpdateCoordinator    checks at the start and every 6 hours; SelfTest, Snapshot, UiWatchdog
  MatDesktop/          COPY of MatDesign's toolkit
tests/                MatBiz.Tests, MatBiz.UiTests
branding/, tools/     the icon and what renders it
docs/images/          the snapshots
```

## Interfaces

| | |
|---|---|
| Command line | `--self-test <file> [--headless]`, `--snapshot <folder> [--language de\|en]`, `--quiet`, `--update`, `--uninstall [--quiet]`, `--configure`, `--start`, `--tray`, and the options `--autostart=`, `--desktop-shortcut=`, `--automatic-updates=`, `--minimize-to-tray=` with `yes` or `no` |
| Data folder | `%LOCALAPPDATA%\MatBiz`, `~/Library/Application Support/MatBiz` |
| Program folder | `%LOCALAPPDATA%\Programs\MatBiz` (per user), `MatBiz.app` (`info.schmoldt.matbiz.desktop`, macOS 13 or later) |
| Packages | `MatBizSetup.exe`, `MatBiz-macOS-arm64.zip/.dmg`, `MatBiz-macOS-x64.zip/.dmg`, `matbiz-update.json` |
| Versions | `main` → `<major>.<minor>.<build>-<date>`, `dev` → `nightly-<build>-<date>`, else `local-<date>` |

## Rules

- **The server decides**: rights, numbers, documents and money are its business. The client never computes what the server answers.
- Business layer: **static classes** only; no SQL or file I/O in models or UI; every permission and policy check in the business layer, the UI only hides what is not allowed.
- Names say what things are; avoid needless nesting; Microsoft C# conventions; `BusinessException(message, field)` for errors a person can fix (the UI shows it at the field).
- UI: list page (toolbar with search, filter and sort above, actions below left, pagination below right) and form page (Speichern, Zurück, gap, Löschen); icons from the MatDesktop
  sprite; colours only from MatDesktop's resources (a UI test checks it). No command palette.
- A control that is added to a panel more than once must be built once (Avalonia refuses a second parent).
- No server names, addresses or passwords in this repository. A secret never goes onto a command line or into a log.
- CI (`.github/workflows/desktop.yml`): every branch builds and tests on Windows and macOS; `dev` publishes the nightly channel, `main` the release channel. macOS jobs of pushes run on the owner's
  Mac mini, those of pull requests on GitHub. A fork can change that line in its pull request: what keeps it off the Mac mini is the approval its runs wait for, so look at changes to
  `.github/workflows` before approving, and register the runner only with `Tools/MacRunner/add-repo.sh MatBizDesktop` (it sets the approval). Only the job `publish` may write.
- Git: branches `main` (release) and `dev` (nightly), work on `wp/<package>` from `dev`. Commits only under the owner's name – no co-author trailers, no assistant names in commits, PRs or
  branch names.
