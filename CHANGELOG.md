# Changelog

All notable changes to XBVault are documented here.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

---

## [3.0.0] — 2026-12-31

### Added

- **Companion Relay Mode (Desktop & Android)** — connecting to an Xbox in Developer Mode now automatically starts `CompanionRelayService` (cross-platform raw `TcpListener` on port `8766` + `UdpClient` discovery on port `8767`, zero admin/netsh permissions required on Windows and identical support on macOS, Linux, and Android)
- **Zero-config LAN auto-pairing with XB Homebrew Vault (UWP)** — pushes registration directly to the Xbox UWP app (`POST /api/relay/register`) and responds to `xbv-discover` UDP broadcasts so the console app pairs automatically within seconds and unlocks full Install, Update, Self-Update, Uninstall, Install from URL, and Install from USB directly from the TV
- **Full streaming LAN Device Portal bridge (ready for XB Homebrew Vault UWP & X-Files)** — per-session 128-bit random `X-Relay-Token` validated in constant time, full Device Portal API forwarding (packages, launch, User Folders / `/api/filesystem/*`, `/ext/smb/*`, system/network/process APIs) with zero-buffering streaming uploads & downloads (`ResponseHeadersRead`), open-proxy protection, and automatic unregister/shutdown on disconnect or exit
- **Live Relay status indicator (EN / PT-BR / ES)** — emerald `Relay ready` / `Relay paired` badge in the Desktop status bar (with tooltip showing the LAN Relay URL) and Android hamburger menu, plus multilingual user pairing documentation in `docs/relay-guide.md`
- **Silent desktop startup at sign-in** — opt in under Application settings to run XBVault in the Windows or Linux system tray or macOS menu bar. This keeps Autoconnect enabled. If the configured Xbox goes offline, XBVault waits for it and restores the Relay when it returns. While in the tray, XBVault defers opening the desktop interface and pauses catalog badge refreshes, package polling, and scheduled update checks.

---

## [2.4.0] — 2026-12-31

### Added

- **Multi-language support (English, Portuguese — Brazil, Spanish)** — full localization across Desktop and Android UIs (all views, dialogs, wizards, tooltips, status bars, validation messages, notifications, and error dialogs) with 1,361 translated keys and 100% key/placeholder parity across `en.json`, `pt-BR.json`, and `es.json`
- **Live language switcher in Settings (Desktop & Mobile)** — new **Language** selector under **Settings → Application** supporting **System default** auto-detection plus all discovered languages; switching updates every open window immediately without restarting and persists to `settings.json` (`Language`)
- **Zero-code extensible localization architecture** — flat JSON catalogs under `XBVault/Localization/*.json` are auto-discovered at build time via wildcard `EmbeddedResource` (no C# changes needed to add new languages), and optional custom/override JSON catalogs placed in `%APPDATA%/XBVault/languages/` (`~/.config/XBVault/languages/` on Linux/macOS) are loaded automatically at runtime; contributor instructions added in `XBVault/Localization/README.md`

---

## [2.3.0] — 2026-12-29

### Added

- **Update All multi-step wizard (Desktop & Mobile)** — new **Update All (N)** buttons on both **Browse** and **Installed** open a dedicated 4-step wizard (**Scan** → **Select Apps** → **Confirm** → **Update**) showing every outdated app (`installed → available`), per-app checkboxes with *Select All / Deselect All*, explicit confirmation before installing, live overall and per-app progress, an **Abort/Stop** button, resilient sequential execution (continuing remaining apps if one fails), and a per-app summary with automatic refresh of Installed, Browse badges, and update notifications; apps requiring legacy package identity migration are clearly badged (`LEGACY ID`) and excluded from batch overwrite to protect save data
- **GitHub Releases URL resolution in Custom Install** — `UrlResolverService` now resolves GitHub release URLs (`/releases/tag/<tag>`, `/releases/latest`, `/releases`, and repository root URLs) directly to the best Xbox/UWP asset (`.msixbundle`, `.appxbundle`, `.msix`, `.appx`, `.zip`), automatically skipping dependency runtimes (`VCLibs`, `.NET.Native`, etc.) and non-Xbox platform builds (Linux/macOS/ARM), with automatic pre-release fallback when `/releases/latest` returns 404 and HTML `expanded_assets` fallback if GitHub API rate-limits unauthenticated requests

### Fixed

- **Xbox OS / Microsoft Store apps leaking into Installed tab** — fixed `InstalledPackage` to use the real Windows `Windows.ApplicationModel.PackageOrigin` enum (`2 = Inbox`, `3 = Store`, `4 = DeveloperUnsigned`, `5 = DeveloperSigned`) instead of the inverted legacy mapping (`1 = Store`, `3 = Developer`); `InstalledViewModel.ShouldDisplayInInstalledList` now hides all Inbox (`2`) and Store/OS Microsoft packages (e.g. `XdashLauncher`, `AdsLauncher`, `Microsoft.XboxDevices`, `Xbox.BroadcastSetup`, `Dev Home`, `Microsoft Edge`) while still preserving uninstallable developer/sideloaded apps (including mouse-hacked builds); also aligned `VersionCheckerService`, `PackageIdentityComparer`, `PortalAppFilesService`, and `LoopbackExemptViewModel` to the real `PackageOrigin` constants
- **False "SUCCESS" on failed updates & stale version verification** — `XboxPackageService.InstallPackageAsync` no longer masks fatal Xbox Device Portal deployment failures (`Success: false`, such as `0x80073CFB` unpackaged/Visual Studio deploy conflicts) as success by matching the previously installed version; fallback verification now checks that the installed version is `>=` the incoming manifest version, and surfaces the real Xbox deployment reason (`LastInstallError`, with an actionable hint for `0x80073CFB`) directly in the UI
- **Duplicate update toasts for side-by-side installs** — `InstalledAppUpdateService.ScanAsync` and `InstalledViewModel.OutdatedCount` now filter system packages and deduplicate by catalog ID keeping the highest installed version, matching Browse badges and the Update All wizard so older side-by-side copies no longer trigger false update notifications

## [2.2.0] — 2026-12-25

### Added

- **MSIX/Bundle full identity parsing** — `XboxResponseParser.ParseMsixIdentity` extracts `Name`, `Publisher`, and `Version` from `AppxManifest.xml` and `AppxMetadata/AppxBundleManifest.xml`
- **Identity migration detection & PFN collision guard (Phase 2)** — `PackageIdentityComparer` detects when a newer catalog version changes package identity and blocks same-PFN collisions against another catalog app or a Store/System app (`InstallFailureStage.Conflict`) before deployment; `PackageInstallService` overlap detection now uses the real downloaded manifest identity instead of `item.AppId ?? item.Id`
- **Guided LocalState migration orchestrator (Phase 3)** — `PackageMigrationService` (wired to `IPortalAppFilesService` / `PortalAppFilesService`) supports **Coexist** mode (`backup LocalState` → `install new` → `restore LocalState` → `uninstall old`) and explicit-confirmation **Swap** mode (`backup` → `uninstall old` → `install new` → `restore`), always retaining backups under `%APPDATA%/XBVault/backups/<catalogId>/` and preserving the old app + backup on partial restore failure
- **Migration UI & `catalogId`-keyed state (Phase 4)** — ignore-update alerts (`IgnoredUpdateCatalogIds`) and `UpdateVersionCache` are now keyed by `catalogId` (surviving PFN/identity changes while staying backward-compatible); Installed and Detail views (desktop + mobile) display `LEGACY IDENTITY` badges, `"Update & migrate data"` action labels, migration confirmation dialogs, and an explicit second-step confirmation dialog when a same-PFN **Swap** migration requires uninstalling the existing app after backup

### Fixed

- **Spoofed-publisher sideloaded apps hidden in Installed tab** — `InstalledViewModel` now preserves `Developer` (`3`) and `Sideload` (`5`) packages even when they carry a Microsoft publisher string, while still filtering genuine Store/System Microsoft packages
- **Clean Install silent wipe guard** — `CustomInstallViewModel` refuses to silently uninstall an existing package matched via a legacy/different identity alias so `LocalState` is not discarded without migration
- **Portal folder upload retry** — `PortalAppFilesService.UploadTreeAsync` retries transient upload failures immediately following `CreateFolderAsync`
- **Headless `InstalledViewModel` cursor initialization** — `AppStartingCursor` is now lazily initialized so unit tests exercising `RefreshPackagesCommand` don't hit a static `TypeInitializationException`
- **All-dependency catalog classification crash** — `CatalogApiService.ClassifyDownloads` now uses `FirstOrDefault` instead of `First` when promoting a fallback main package, avoiding an `InvalidOperationException` if every asset matches dependency patterns
- **`SelectableDep.DisplayName` object-initializer ordering** — `DisplayName` now defaults lazily to `FileName` instead of capturing an empty string before `FilePath` is initialized
- **Zero-warning Release build** — resolved `CA1001` in `SystemInfoWindow` (switched to `DispatcherTimer`), `CA2027` in `XrayAgentService` (cancelled delay CTS when read wins), and `CS0067` in test stubs
- **USB `icacls` failure detection** — `UsbPermissionViewModel.BlockFailed` now trims leading whitespace after `"Failed processing"` so non-zero failure counts are detected instead of silently returning `false`
- **Crash Data selection & busy-state recovery** — moved `[NotifyPropertyChangedFor(nameof(IsCrashDumpSelected))]` onto `SelectedCrashDump` in `CrashDataViewModel`; added `try`/`finally` guards around `IsConnecting` (`MainViewModel.ConnectAsync`) and `IsTestingConnection` (`SettingsViewModel.TestConnectionAsync`); prevented `InspectorViewModel` constructor from writing `settings.json` on instantiation; lazily initialized `Cursor` instances across remaining ViewModels for headless safety
- **False "Update available" after installing apps with mismatched manifest versions** — `PackageInstallService` and `PackageMigrationService` now auto-record a local version override in `LocalOverrideService` (`local-overrides.json`) whenever an installed official catalog artifact's manifest `Version` is lower than the catalog's listed `Version` (e.g. Inferno `0.4.2.1` shipping manifest `0.4.2.0`, Virtua Racing `1.0.2` shipping `1.0.0.0`); the override applies only to that exact catalog version so genuine future releases still surface updates automatically; also added shipped `versionOverrides` for `inferno` and `virtua-racing`

## [2.1.0] — 2026-12-24

### Added

- **Nostalgic Xbox effects on About** — desktop `AboutWindow` and mobile `MobileAboutView` keep their classic layout and gain an interactive `NostalgicRippleLayer`: Xbox-green concentric ripples on click/tap, a golden-green burst & emblem pulse when tapping the app icon, soft ambient orb pulses, floating emerald bokeh motes, and a periodic diagonal Blades sheen sweep (runs only while About is open; Splash stays clean)
- **Package identity aliases (Phase 1)** — `PackageOverrideService` and `LocalOverrideService` now support `packageIdentityAliases` (matching by PFN and/or package name, with duplicate-ownership ambiguity rejection, non-Store/System origin guard, and full backward compatibility with legacy local overrides); `CatalogItem` supports optional `packageIdentity` metadata; design spec documented in `docs/feature-package-identity-migration.md`
- **Direct release ZIP download in update dialog** — the self-update alert now resolves the matching platform `-<rid>.zip` asset directly from GitHub releases (validated against the repository's `/releases/download/` URL base) and labels the button **Download ZIP**
- **Auto-dial connect from detail views** — clicking **Connect** inside an item detail view opens the connection dialog and starts dialing immediately (one-shot `AutoStartOnOpen`, never auto-dialing when opened normally)
- **Installer bundle hint on extraction failure** — when an archive contains setup scripts (`.bat`/`.ps1`/`.sh`/`.command`) instead of an Xbox package, XBVault now explains that it's an installer bundle and includes the publisher's setup guide link when available

### Changed

- **Faster startup (desktop & Android)** — replaced the fixed 2-second splash delay with a `Dispatcher.Yield` pass so the main window builds as soon as the splash renders (desktop startup median reduced from ~4.0 s to ~2.0 s)
- **Batched File Explorer entries** — directory navigation and refresh now apply entries via `AddRange` instead of per-item adds, cutting 10,000-entry UI notifications from 10,002 down to 3 (median 61 ms → 27 ms)
- **Explorer & catalog SRP extractions** — extracted `ExplorerListingBuilder`, `TransferResultPresenter`, and `CatalogBadgeUpdater` with focused unit tests and `ISftpService`-based ViewModel testability
- **Clearer update tooltip** — Installed tab update button tooltip now names the selected app and installed version; tooltip padding/width refined in `BladesTheme`

### Fixed

- **Version comparison & unknown version display** — new `VersionComparison` helper normalizes 1–4 part versions (treating missing components as `0`, so `1.2` equals `1.2.0.0`); unparseable catalog versions (`"latest"`, dates) display as `version unknown` instead of triggering false update signals
- **Unified catalog matching & duplicate-install resolution** — `BrowseViewModel` and `InstalledViewModel` now share `VersionCheckerService.ResolveInstalledPackages`, keeping the highest installed version when old + new builds coexist, prioritizing exact identity matches over looser heuristics, restricting subtitle matching to `:` / ` (`, and filtering out non-package web URLs (e.g. `default.php`) from token matching
- **Explorer tree recovery & stale navigation guards** — failed folder expansions reset `HasLoaded` so retrying works; repeated expansions share the in-flight load; out-of-order navigation responses and returning to the drive list cancel stale requests cleanly; `RefreshAsync` now preserves the `..` entry at drive roots
- **Shared `HttpClient` disposal bug** — `GitHubReleaseCheckerService.Dispose()` no longer disposes the process-wide static `HttpClient`

## [2.0.7] — 2026-09-10

### Added

- **Android soft-keyboard awareness for wizard screens** — `MobileWizardShell` subscribes to Avalonia's platform `IInputPane` (`TopLevel.InputPane`) and reacts when the virtual keyboard opens: the hero banner collapses to a one-line title bar, the title bar shrinks, the breadcrumb compacts to a "Step n of m" summary line, scroll room is reserved for the occluded keyboard height, and the focused field is brought back into view — so more form fields fit and stay reachable while typing. Pure documented cross-platform API (no per-platform insets code).

### Changed

- **Unified item detail flow** — the detail view (desktop `ItemDetailWindow`, mobile `MobileDetailView`) now derives its actions from the Xbox connection state + installed badges instead of manual mode flags:
  - Not connected → inline "Not connected" notice with a **Connect** button; connecting refreshes the detail in place
  - Not installed → **Install**
  - Installed, up to date → "Installed" status + **Reinstall** / **Uninstall**
  - Installed, outdated → "Update available" status + **Update** / **Uninstall**
  - Manual "Check Installed"/"Re-check" buttons removed — install state is always resolved from the connected Xbox


### Fixed

- **Connecting now actually marks the app connected** — `ConnectionViewModel.ConnectAsync` tested the connection but never called `MarkConnected()`, so every connect path (sidebar, detail, mobile) left the app "not connected" and a still-open detail window stayed stale. Connect now flips the state and the detail refreshes its buttons/badges in place
- **Detail Update/Install buttons stayed disabled after connecting** — button enablement (`CanInstallXboxItem`) was derived but never re-notified when the connection state changed; it's now raised with the derived detail state
- **Reinstall/Uninstall from the browse detail did nothing** — they relied on `SelectedInstalledPackage`, which is null when the detail opens from Browse; they now fall back to `CatalogItem.MatchedInstalledPackage` (resolved during badge refresh)
- **Uninstall from the detail view lacked feedback** — full flow added on desktop + mobile: confirm dialog, spinner overlay ("Uninstalling..." + indeterminate progress), badge refresh, then close on success or inline error on failure
- **Post-install verification race (false FAILED)** — the installed-packages API could report stale data right after the package manager settled, and the fragile `identity_` prefix match rejected legitimate installs. A genuine settle (202 + Ready) is now trusted as success; only premature settles fall back to package-list verification (`NeedsVerification`)
- **Uninstall confirm dialog crashed (missing asset)** — the confirm used a nonexistent `installed-trash-20.png`; the correct `installed-uninstall-20.png` is now referenced (desktop + mobile)

## [2.0.5] — 2026-08-29

> Note: these changes landed after the v2.0.4 tag but the version bump was
> only applied later, so they were temporarily carried under the 2.0.4 label.
> They belong to **2.0.5**.

### Added (matcher / overrides)

- **Catalog override table** — `package-overrides.json` matured via a full package sweep (`build/catalog-sweep*.ps1`); `VersionCheckerService` uses the enriched table to resolve catalog–installed identity mismatches across the whole catalog
- **Local override auto-recorded** — installing a package whose identity differs from the catalog now auto-records a local override (`LocalOverrideService`) so future matches use the real PFN/FullName instead of the stale catalog entry
- **Item detail from installed card** — clicking an installed card opens the item detail overlay/window with reinstall + uninstall in installed mode (desktop `ItemDetailWindow`, mobile `MobileDetailView`)

### Added (updates)

- **Update check on startup** — `CheckForUpdatesOnStartup` setting is now honored (default on); the Android path runs the update check at startup
- **Download button on update dialog** — the "update available" dialog (desktop + mobile) now has a **Download** button that opens the release URL to fetch the newest build

### Added (System Info)

- **Redesigned against the WDP contract** — System, Network, Process and Performance panels rebuilt for the real Device Portal API (desktop + mobile), backed by full domain tests

### Fixed (install / sideload)

- **Bundle installs verified correctly** — `.msixbundle` installs no longer report a false `FAILED` verdict; the verify step reads the bundle identity from `AppxMetadata/AppxBundleManifest.xml` instead of falling back to the filename
- **Dep install no longer hangs** — a dependency deploy returning `0x80073D02` ("apps need to be closed") no longer polls forever; it's treated as already-present and skipped, and only the package being installed is killed (target-identity filter, no blanket kills)
- **Dep install stops polling never-resolving D02** — the dep-install state poll gives up on a never-resolving `0x80073D02` instead of spinning forever
- **Reinstall preserves app data** — reinstalling no longer uninstalls first (which wiped the app's `LocalState`); it installs over the existing package and keeps local data. Confirmation messages updated on desktop + mobile

### Fixed (mobile)

- **Sideload wizard success hero de-duplicated** — success hero no longer renders twice
- **Sideload wizard install hero oversized** — the 100px install hero no longer clips or misaligns
- **"Close all" overlay double-pop** — uninstall/close-all detail overlay layers no longer stack (double-tap leak)
- **Wizard step-3 diagnostics** — main package name + dependency diagnostics now correctly logged
- **Confirm-dialog icon missing** — the `avares://` string was bound directly to `Image.Source` and never resolved at runtime; icons now load via `AssetLoader.Open`
- **Uninstall spinner clipped** — the card's 20×20 `CdSpinner` (hardcoded 64×64 CD image) clipped and misaligned; replaced with an indeterminate `ProgressBar`

### Fixed (transfers / downloads)

- **Large transfer no longer times out** — uploads/downloads use a dedicated infinite-timeout client (`TransferHttp`) with per-request cancellation caps instead of dying on the blanket 30s HTTP timeout
- **Portal folder download as ZIP** — downloading a portal folder now bundles it as a ZIP, fixing Android SAF multi-file transfer

### Added (security)

- **SEC2 AES-256-GCM secrets** — credentials encrypted with managed AES-256-GCM (machine-bound key, no P/Invoke) replacing legacy XOR; identical behavior on Windows/macOS/Linux/Android; `AppUrls` centralizes app/service URLs

### Changed

- **Composition root extraction** — app wiring moved into `AppServices`, split per-platform into `DesktopUiActions` / `MobileUiActions` (App.axaml.cs went from ~1,693 to ~376 lines). No DI container; property-passing throughout
- **Source file validation** — custom install rejects unsupported file types (e.g. `.iso`) at browse/analyze time; **Analyze Package** and **Next** stay disabled until a valid package (`.appx`/`.msix`/`.appxbundle`/`.msixbundle`/`.zip`) or folder is picked
- **Tech-debt quick wins** — `async void` handlers converted to `FireAndForget` with context logging; `CustomInstallViewModel` implements `IDisposable`; every bare `catch {}` annotated or logged
- **751 tests passing** (desktop + Android build clean)

---

## [2.0.4] — 2026-08-27

### Added

- **Abort button on install/update** — the Close button becomes "Abort" during an active install; a `CancellationToken` is now threaded through the entire install/update chain
- **Adaptive Browse badges** — shows freshness (`NEW` / `RECENTLY UPDATED`) while disconnected and switches to update status (`UPDATE AVAILABLE` / `UPDATED`) once connected to the Xbox
- **InstalledView package identity** — cards show the real `PackageRelativeId` when the catalog name matches the installed name (ambiguity hint)

### Fixed

- **No auto-uninstall on update** — the app no longer removes existing packages when updating; it warns the user to check for duplicates and uninstall manually
- **Matcher false positives** — `doom64ex` and `uhexen2` no longer match as gzdoom mods; tightened prefix guards (min 6 chars) and name-ratio checks
- **Package name overrides** — "Doom64EX Classic" and "uHexen2" mapped to the correct catalog entries via `packageOverrides`
- **Update hanging** — Xbox `IdleScreen` (screensaver) blocking the package manager no longer causes an infinite wait; the app auto-terminates blocking apps and uses size-based timeouts (2/5/10 min by file size)
- **Uploaded files renamed** — files uploaded via the mobile file explorer no longer get the `xbvupload` prefix; original filenames preserved
- **Log download 0-byte ZIP** — Android SAF content-URI path issue fixed; logs now save correctly via `OpenWriteAsync`
- **Screenshot save 0-byte** — same SAF root cause, same fix
- **New folder not appearing** — mobile file explorer now refreshes after folder creation
- **Upload crash** — upload handlers catch exceptions instead of crashing the app silently

### Changed

- **LogsView button polish** — floppy-disk icon, shorter labels (Save/Share), spacing between buttons
- **CancellationToken propagation** — 15 CA2016 warnings eliminated along the edit chain
- **390/390 tests passing**

---

## [2.0.3] — 2026-08-25

### Added

- **Matcher overhaul** — catalog-to-installed matching rewritten with 10+ strategies replacing prefix-only matching: alphanumeric normalization, prefix matching, PFN / FullName signals, download-URL token matching, suffix stripping, override priority, and false-positive guards (directional prefix checks, min display-name length, strict ID lengths)

### Fixed

- **Xbox WDP upload format** — manual multipart body matching the browser format; fixes 400 "Missing .msix" errors
- **Large file OOM** — all file uploads now stream from disk via `StreamContent` / `ConcatStream` instead of loading into memory
- **Sideload dependency refresh** — dependency list updates when new deps are added in the sideload wizard
- **Portal download failures** — improved error handling for indirect share links (GoFile, Google Drive, OneDrive)
- **Install verification** — better post-install state checking

### Mobile

- **Save Log button** — the logs screen now has a button to save the current log to file

### Changed

- 6 compiler warnings eliminated (CA1844, CA1861, CA1835, CS8604)
- **48 unit tests** — comprehensive matcher coverage (10+ strategies, real-world scenarios, false-positive regressions)

---

## [2.0.2] — 2026-08-25

### Fixed

- **X-Files / sideload install false failures** — package manager retries on resource-in-use (`0x80073D02`) instead of failing immediately (Xbox releases DevHome/XboxDevices locks within ~10–20 s)
- **Large package upload crash (OOM)** — sideload uploads stream files via `StreamContent` instead of loading the whole package in memory; fixes OOM on packages > 200 MB (e.g. 574 MB appx)
- **Screenshot intermittent failure** — capture retries up to 5× with a 1 s delay before reporting failure (Xbox WDP occasionally returns transient HTTP 500)

---

## [2.0.1] — 2026-08-25

### Added

- **Safe area + system bars** — content respects status/navigation bar insets; white status-bar icons via `RequestedThemeVariant="Dark"`; graceful fallback on pre-Android-15 devices
- **URL resolver** — indirect share links from GoFile, Google Drive, and OneDrive are resolved and downloaded automatically for sideload
- **Version overrides** — `package-overrides.json` supports catalog-version-gated `versionOverrides` mapping catalog versions to actual Xbox manifest versions, eliminating false update positives (e.g. Sonic 2 SMS `2.9.2` → `2.9.0.2`)

### Fixed

- **SAF file picker** — Android `content://` URIs correctly copied to temp files instead of silently failing
- **Back during analysis** — pressing back while analyzing dependencies cancels cleanly instead of leaving an infinite spinner
- **Sideload polish** — breadcrumb icons, local filename display, Done button enabled only on success, CdSpinner during install
- **Android back button** — walks back through tab history and overlays; exits only on Browse with empty history
- **Installed tab dropdown** — flyout closes via `Dispatcher.UIThread.Post(Background)` to avoid suppressing the command binding

### Changed

- **Release notes template** — release body sourced from `release-notes/v{version}.md`, preventing CI from overwriting curated notes
- **VirusTotal links** — scan results appended as a collapsible section
- 11 build warnings eliminated (CA1707, CA1822, CA1001, CA1816, CA1861, CS0067, CS8601/CS8602/CS8625)
- New tests: 20+ URL resolver + version-override logic, safe-area behavior on Android 11 and 15+

---

## [2.0.0] — 2026-08-24

### Added

- **Android mobile app** — full portrait mobile port on .NET Android (`net10.0-android36.0`, arm64) with Avalonia 12; splash + main shell with tabs (Browse, Installed, Tools, Settings), top bar, and safe-area insets
- **Mobile views (~26)** — Browse grid + detail, custom install wizard, connection overlay, installed cards, file explorer, sideload wizard, logs screen, tools overlays, notifications, jobs, about, settings, and mobile dialogs (confirm / input / info / QR / error)
- **QR connect share** — connection shared/received via QR code
- **GoFile sharing** — upload + share logs/packages through GoFile
- **URL resolver foundation** — indirect share host resolution (GoFile, Google Drive, OneDrive)
- **`IAppLogger` + `SerilogAdapter`** — logging abstraction introduced; services migrating off the static logger
- **`FireAndForget` helper** — high-risk `async void` event handlers made exception-safe
- **Desktop usability** — home button, flyout close, uninstall feedback, log-level sweep

### Changed

- **Three-project structure** — `XBVault` (shared), `XBVault.Desktop`, `XBVault.Android`
- **CI** — Android build pipeline (JAVA_HOME to JDK 21, SDK 36), standalone APK added to release assets, VirusTotal APK scanning, Android test job platform
- **SSH.NET upgraded to 2026.0.0** — security fixes
- **macOS** — `xattr` helper script + Gatekeeper/codesign troubleshooting docs
- **Wiki** — 14 user-facing pages added (`wiki/`)
- **Launcher icons + native splash** — adaptive launcher icons regenerated

---

## [1.4.0] — 2026-08-13

### Added

- **.NET 10 migration** — app and tests moved from `net8.0` to `net10.0` (release builds stay self-contained)
- **Background tasks + notification center** — periodic background work and consolidated notifications; replaces the old connection monitor
- **App updates** — periodic update scan (`app-updates` background task), update badge, per-app "ignore this update" toggle, retry downloads, per-stage install error surfacing
- **Autostart app on connect** — flyout toggle, badge, launch hook
- **Screen-level settings** — save / discard / reset with an unsaved-changes badge
- **Compact Installed toolbar** — actions hamburger and icon-only buttons
- **External USB HDD detection** — detects external HDDs and elevates `icacls` in the drive-prep wizard
- **Lazy autoconnect + startup connect** — connection flow no longer auto-connects on window open

### Changed

- Connection monitoring folded into background tasks (dedicated monitor removed)

---

## [1.3.1] — 2026-08-08

### Fixed

- **File navigation races** — rapid navigation (quick folder clicks, fast tree expansion) could start overlapping SFTP listings that raced and returned wrong or empty trees/lists. In-flight navigations are now cancelled, re-navigation to the same path is skipped, and tree expansion honours cancellation.
- **Slow folder / ZIP uploads** — remote directories are now created in a single batched pass (deduplicated, parent-first) instead of one `mkdir` round trip per file, eliminating dozens/hundreds of shell commands on large trees.
- **Slow uploads / downloads (buffering)** — the SFTP transfer buffer now scales up to 1 MB for files > 1 GB (previous cap 512 KB); download size probing no longer performs a redundant double stat.
- **Slow downloads (SSH.NET read path)** — upgraded SSH.NET from 2024.2.0 to 2025.1.0, which overhauls the SFTP read path: read-ahead is now built into `SftpFileStream` (previously sequential reads with a single ~32 KB request in flight at a time, so round-trip latency dominated), plus array-backed SFTP packet buffers and `ArraySegment` channel data. Upstream measured 3–20× faster stream copies on high-latency links.
- **Unnecessary shell round trips on upload** — `CreateDirectoryAsync` now verifies the directory actually exists before falling back to the shell `mkdir`, avoiding a shell command when the folder is already present.
- **Shell command timeouts now cancellable** — a user cancel is distinguishable from a timeout, and cancelled commands stop promptly instead of waiting out the full timeout.

### Changed

- **Transfer diagnostics** — a transfer sampler logs instantaneous speed every 2 s, warns when a transfer stalls (no data for 5 s), and logs a per-file summary (average/peak speed). Batch transfers log an overall summary and, on failure, the failing file, progress, and elapsed time — making slow transfers much easier to diagnose.
- **Window titles** — all windows and dialogs now use `XBVault - ...` titles (dynamic for error/input/confirm dialogs), which also lets OBS Window Capture target dialogs individually.

---

## [1.3.0] — 2026-08-07

### Added

- **User Files portal browser** — File Explorer browses app `LocalAppData` / `DevelopmentFiles` via the Dev Portal REST API (read-only `User Files:\` tree root), with recursive listing and per-file / multi-file download
- **Portal folder creation** — "New Folder" works inside an app's `LocalAppData` through the portal API
- **Portal rename / delete** — rename and delete entries inside an app's `LocalAppData` / `DevelopmentFiles` through the portal API (folders created through the portal are now fully manageable)
- **X-Files Enablement wizard** — one-click tool that auto-detects the X-Files UWP app and applies its loopback exemption (via `checknetisolation` over SSH), so the app can reach the console's own Dev Portal REST API
- **Loopback Exempt Manager wizard** — apply or remove the loopback exemption for any installed app and check its current status, with post-command verification
- **Portal loading overlay** — dim + spinner overlay over the file tree and list while portal REST listings are in progress (replaces the stale "Loading..." tree placeholder)
- **UI scale to fit screen** — main window content auto-shrinks to fit the display work area (fixes clipping on HiDPI / high display-scaling setups), plus a UI scale setting (80–120%) to tune interface size

### Changed

- **Tools page layout** — X-Files Enablement and Loopback Exempt Manager live under XBOX ACTIONS (moved below EXTERNAL MEDIA TOOLS); the four XBOX ACTIONS buttons now fit on a single row
- **X-Files detection** — matches `X-Files` / `XFiles.Xbox` package family name (normalizes hyphens/spaces/dots) instead of exact-name substring
- **Quick wizard opens on step 2** — X-Files Enablement skips the Overview step; detection result shows only after the package list loads (no red "not found" flash)
- **Wizard icon** — the X-Files step header now uses a folder icon instead of a game-pad icon
- **Wizard run verification** — a successful `checknetisolation` exit code is treated as success; the `-s` post-check is best-effort because the console SSH shell may not echo its output
- **Logs moved into Settings** — removed the Logs sidebar tab; the live log console is now opened from a "Logs screen" button in Settings (Ctrl+Tab cycling still reaches it)
- **Compact sidebar** — reduced nav item padding/font size so all tabs fit on shorter displays
- **Larger default window** — default main window height raised from 860 to 1000 for more content room on large screens

### Fixed

- **Wizard step overlap** — quick (X-Files) and full (app selection) panels shared the same visibility binding and rendered stacked; each mode now shows only its own panel
- **Wizard nav buttons delayed** — Back / Next / Cancel are now always visible and only disabled while busy, instead of appearing after the package load finishes
- **Tab switching from Settings** — GoToLogs no longer bounces back to Browse; sidebar selection is now one-way with explicit per-item switching

---

## [1.2.0] — 2026-07-28

### Added

- **Auto-update checker** — compares installed version against latest GitHub release, surfaces update availability
- **NEW / UPDATE catalog badges** — catalog items marked as new or as updates to installed packages
- **Outdated-cache detection** — flags and refreshes stale catalog caches
- **linux-arm64 build-matrix entry** — new release RID (`linux-arm64`)

### Fixed

- **Update flow fixes** — corrected version comparison and update-request handling
- **Cancel connection dialog no longer shows error popup** (#4) — cancelling the connection flow now exits cleanly

---

## [1.1.1] — 2026-07-19

### Added

- **Custom install UX polish** — improved custom install wizard interaction and shortcuts
- **Single-instance mutex** — launching a second XBVault instance activates the existing window instead of starting a duplicate

### Fixed

- **x64 target-arch package filter** — package filter uses x64 as the target architecture (fixes #2)
- **"Higher version" install errors** — skip install attempts when the installed version is already newer; added issue templates

### Changed

- **CI release verification** — robust filename extraction (`unzip -Z1`), trailing-space trim in verify step

---

## [1.1.0] — 2026-07-12

### Added

- **XRay / Inspector integration** — TCP agent discovery on ports 9000–9009, real-time Xbox log streaming, Lua REPL with command history and output formatting
- **Keyboard shortcuts** — Escape to close dialogs/windows, Ctrl+Enter for quick actions
- **AvaloniaEdit console** — syntax-highlighted Lua REPL in Inspector view with `FiraCode Nerd Font`
- **Inspector guide docs** — comprehensive developer pitch page: what XRay is, advantages over ad-hoc tools, connection guide
- **Window maximize/restore button** — toggle between maximized and restored window state from title bar
- **Filter overlay** — catalog filter panel with improved layout and UX
- **Custom install wizard logging** — Trace/Debug/Info/Warn/Error logging across `CustomInstallViewModel`, `PackageInstallService`, and `XboxDeviceService` for diagnosability

### Fixed

- **File lock on custom install** — ZIP extraction kept file handle open during `ZipFile.ExtractToDirectory`; switched to explicit `using` block to close before analysis
- **WaitForPackageManagerReady infinite loop** — error `-2146762496` (0x800B0100, TRUST_E_NOSIGNATURE) not recognized as "idle" state; added `IsSignatureError()` helper to break the loop after 120s timeout
- **Input validation in custom install** — `AnalyzeAsync` now validates `SourcePath`/`SourceUrl` before use; empty or whitespace-only input shows error message instead of proceeding
- **BladesTheme CheckBox/RadioButton resource keys** — corrected Avalonia Fluent resource keys (`RadioButtonOuterEllipseStroke*`, `CheckBoxCheckBackgroundStroke*`, `*Foreground*`); stroke colors corrected to `#8B8D91` normal, `#B5E665` on hover
- **Item detail error display** — replaced red error card with plain text below "Install failed" message

### Changed

- **Performance tuning** — Skia GPU cache increased, dirty-rect clipping enabled for reduced CPU usage
- **Tab transitions** — smoother cross-fade between Browse/Installed/Tools/Logs tabs
- **Disabled icon set** — visual feedback for inactive/disabled UI elements
- **Inspector console polish** — improved log streaming display and REPL output formatting

---

## [1.0.1] — 2026-07-05

### Added

- **Pre-flight checks** — validates Xbox connection before install/uninstall operations
- **CLI parameters** — command-line flags for headless or scripted usage
- **Helper scripts** — convenience scripts for common development tasks

### Fixed

- **Package manager state polling** — improved detection of install/uninstall completion states

---

## [1.0.0] — 2026-07-01

### Added

- **Installed card overhaul** — redesigned package cards with status indicators and action buttons
- **Catalog overlay** — detailed overlay view for catalog items with install/dependency info
- **Multi-strategy package matching** — improved matching of installed packages to catalog entries using name, version, and family
- **Download flyout** — progress flyout during package download with speed and ETA
- **Disabled icon set** — visual treatment for inactive/disabled toolbar buttons
- **File drop dialog** — enhanced drag-and-drop with file type validation and unsupported format warnings

### Changed

- **Post-1.0 stabilization complete** — feature-complete, refactored, tech-debt-reduced for stable release

---

## [0.9.6] — 2026-06-30

### Added

- **Drag & drop package install** — drop `.appx` / `.msix` / `.appxbundle` / `.zip` onto Browse or Installed grids → CustomInstall window opens with file pre-loaded and auto-analyzes
- **Visual drop overlay** — blue highlight with icon + "Drop package to install" text on valid drag-over
- **Architecture filter** — `FilterByArchitecture()` discards packages not matching target console architecture from catalog results
- **Retry loop** — 5 attempts on HTTP 409/503 during package upload (handles wired/WiFi flakiness)
- **InstalledView auto-refresh** — switches to Installed tab triggers `RefreshPackagesCommand`, newly installed packages appear immediately
- **Unsupported file dialog** — `ErrorDialog` warns when dropped file is not a supported package format
- **Screenshot save status** — green background + checkmark icon on success, red on failure, blue on info
- **Tab-aware polling** — `GET /api/resourcemanager/processes` only runs while Installed tab is visible (not in background)

### Fixed

- **Drag-drop flickering** — overlay registered on stable `Panel` wrapper, not on ListBox; `IsHitTestVisible="False"` on overlay prevents DragLeave/DragOver loop
- **Package manager state polling** — handles HTTP 204 NoContent as idle state (Xbox never returns 404), parses 200+JSON `Success:true` as completion signal, logs unexpected status codes at Warn
- **ScreenshotWindow status colors** — was hardcoded to Danger (red) for all messages, now dynamically green/red/blue per severity
- **SHA256 checksums + VirusTotal links** — release body appends instead of overwriting previous results
- **JSON parse errors** — logged properly instead of silent catch

### Assets

- `Assets/Icons/droppackage-64.png` — new icon for drag-drop overlay (Lanczos resize)

---

## [0.9.5] — 2026-06-28

### Added

- **Animation System (Stages 1–6)** — page transitions, sidebar hover glow, brand pulse, connect pulse, dialog fade behavior, status bar animations
- **File Explorer refinements** — cursor states, path guard, go expand, layout adjustments, new file type icons, ViewModel null guards
- **CI/CD** — Cloudflare Pages docs deployment, SEO (og:image, sitemap, Search Console)
- **Developer tooling** — build scripts for artifact management, `.editorconfig`, `.vscode/` configs

### Removed

- `Models/MemeLines.cs` — dead code (156 lines)

---

## [0.9.4] — 2026-06-26

### Added

- File Explorer CRUD — upload, download, rename, delete, mkdir with SFTP
- Sidebar navigation — Browse, Installed tabs with active state indicators
- Package installation with progress reporting and cancellation
- Screenshot capture (single + live periodic)
- System info viewer
- Process list with running/suspended state
- Network info viewer
- Performance monitoring (CPU, memory, GPU, temp)
- Xbox restart/shutdown from Tools view
- First-run setup wizard
- USB media drive activation (Windows)
- Crash data viewer
- Custom install with file picker
- Settings persistence with auto-hide success notification
- Log viewer with level filtering
- i18n foundation — Portuguese + Spanish translations, language switcher
- GitHub Actions CI — multi-platform build (.NET 8, Avalonia 12)
- Dev Portal shortcut
- Splash screen with minimum 2s delay

---

## [0.9.0] — 2026-06-23

### Added

- Initial public release
- Xbox connection management (WMI discovery + manual config)
- Package browsing from remote catalog
- Package install/uninstall
- Basic file upload via Xbox REST API
- Debug logging infrastructure
