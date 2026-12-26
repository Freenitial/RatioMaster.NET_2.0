# Changelog

## 2.4.0

- **Upstream** - thanks to [NikolayIT](https://github.com/NikolayIT/RatioMaster.NET): recent updates from og software are taken into account.
- **Shutdown and sleep** - Windows can shut down without being blocked: sessions are saved and stopped first. Nothing is counted while the computer sleeps.
- **Torrents** - more valid files are accepted, and a tab keeps working after its `.torrent` is moved or deleted.
- **Trackers** - failed announces are retried less and less often, imperfect answers are tolerated, and the upload pauses when this download is the only leecher.
- **Client profiles** - add qBittorrent 5.3.1 (default) and Transmission 4.1.5.
- **Interface** - the mouse wheel scrolls smoothly and no longer changes a closed list, shortcuts work as soon as the window opens, Ctrl+Tab changes tab, START is always blue, and an idle window no longer uses the processor.
- **Phones and small windows** - the layout adapts to the width, so labels and fields no longer overlap, in every language.
- **Reliability** - a damaged session file is kept aside, invalid numbers are refused before the start, and unexpected errors go to `errors.log`.
- **macOS** - Command shortcuts, application menu, and `.torrent` files opened from the Finder.
- **Dependencies** - .NET 11 final, Avalonia 12.1.6.

## 2.3.0

- **Languages** - the interface is available in 42 languages. It follows the system language and can be changed in the ⓘ panel; Arabic, Hebrew and Persian are laid out right to left.
- **Ports and peers** - tabs of one client share its listening port, drawn from that client's usual range and kept between launches. Incoming connections, including encrypted ones, are answered as that client would.
- **Client profiles** - add qBittorrent 5.2.4 (default), Transmission 4.1.3 and Deluge 2.2.0; µTorrent 3.6.0 moves to build 47254 and BitTorrent to 7.11.0. µTorrent 3.5.5, 3.5.4 and BitTorrent 7.10.3 are retired: their tabs move to the current version of the same client and keep its port.
- **Announces** - escaping, headers, address parameters and announce intervals follow each client more closely. Each session reports its own transfer, and Finished (%) follows the progress reached.
- **Tracker responses** - a refused completed announce is retried, a pending one is sent before stopping, stopped is only sent after an accepted started, and manual updates wait for the tracker's minimum interval.
- **Several torrents** - open several files or a whole folder at once. A torrent already open for the same tracker is detected.
- **Accessibility and saving** - screen-reader names and full texts in tooltips; counters and progress are saved after each accepted announce, and sessions from 2.0 are migrated.
- **Dependencies** - Avalonia 12.1.4.

## 2.2.0

- **Linux AppImages** - fix the glibc startup error on Ubuntu 22.04 and preserve portable settings between launches.
- **Torrent and session reliability** - validate cached torrents, reload changed files, and keep counters and saved tabs consistent.
- **Tracker robustness** - reject malformed responses and ambiguous client profiles; reduce memory use when processing peer lists.
- **Interface and activation** - prevent actions on closed tabs, respect active-session input locks, and improve single-instance activation.
- **Android 17** - handle local-network permissions and cancelled starts while preserving public tracker access when optional LAN access is denied.
- **Dependencies** - use stable Avalonia 12.1.3 and SkiaSharp 3.119.4 with the official .NET 11 RC1 toolchain; no nightly packages.
- **Build organization** - centralize generated files under `artifacts`, keep release packages in `Installer/Output`, and detect Visual Studio 2026 build tools.

## 2.1.0

- **UDP trackers** - announce and scrape over UDP with IPv4/IPv6 support, cancellation and bounded
  retransmissions. UDP trackers require a direct connection; the proxy options apply to HTTP/HTTPS.
- **v2 and hybrid torrents** - load v1, v2 and hybrid metadata with size, hash and integrity checks.
  The selected client profile is checked before starting a pure v2 torrent; hybrids retain their v1
  identity where required. Transmission 4.0.6, µTorrent and BitTorrent profiles exclude pure v2.
- **Pause and automatic recovery** - pause and resume a session without changing its identity.
  Upload pauses when the tracker reports no leechers and resumes when they return through normal
  announces; a manual pause remains independent. Upload and download keep separate Random controls.
- **Reliable counters and completion** - resume the counters belonging to the loaded torrent, keep
  them isolated between tabs, and freeze elapsed time when a session stops. Queued display updates use coherent current state; graph samples account for elapsed time. When completion and an
  automatic stop coincide, completion is announced first; a successful finish is recorded only after
  the final notifications succeed.
- **Tracker retries and feedback** - temporary connection failures preserve pending announce events
  for retry. An explicit tracker refusal stops the affected session, including an empty failure
  message. Tracker warnings remain visible without stopping the session, and valid announce intervals
  longer than a day are respected.
- **HTTP compatibility** - read complete replies without waiting for the server to close the
  connection, validate compressed responses within size limits, and keep redirects inside a common
  timeout. Escaped tracker URLs, existing query parameters and per-session tracker IDs are preserved.
- **Proxy and IPv6 connections** - improve HTTP CONNECT and SOCKS4/4a/5 negotiation, authenticated
  proxy handling, IPv4 fallback and IPv6 proxy endpoints. Listener collisions and cancellation stay
  isolated to the affected session.
- **Updated client profiles** - add qBittorrent 5.2.3 and 5.1.4, µTorrent 3.5.4 and BitTorrent
  7.10.3 (44429). Correct build-specific µTorrent identities, Transmission 4.0.6 key and encoding
  rules, and libtorrent-based identity generation.
- **Custom identities and profiles** - keep raw peer IDs consistent between HTTP, UDP and the peer
  handshake, with a readable `hex:` form for binary IDs. Generated keys follow the selected profile's
  refresh policy while custom keys remain untouched. A validated `clients.json` can extend or override
  the catalogue; invalid files leave the built-in profiles available.
- **Safer saved sessions** - save setting changes, edited tracker URLs and torrent counters with
  atomic replacement and a previous-snapshot backup. Recovery keeps the healthy backup intact. Fallback storage is isolated per installation;
  resetting one tab's settings preserves its counters and the other tabs. Missing profiles and older
  settings receive explicit migration handling.
- **Clearer controls and status** - shorten stop-condition labels, colour the seeder/leecher counts,
  and keep specific session statuses in one line below the terminal. A taller status bar and matching default window height provide
  more breathing room. The leechers/seeders ratio is available as an automatic stop condition.
- **Desktop and phone layouts** - retain the tabbed landscape/portrait interface, align the main
  action buttons, and shorten button captions only when space is limited. Thin scrollbars have a
  wider interaction area and a clean focus outline; the changelog viewer adapts to the available screen size.
- **Terminal tools** - filter, copy or save displayed log lines and choose whether to follow new
  output. Bounded queues and batched text updates reduce repeated text rebuilding while keeping the
  terminal selectable and independently scrollable. Clear resets both the log and graph; Set defaults uses the same cleanup without erasing torrent counters.
- **Manual updates and desktop closing** - confirm a manual tracker update with a live countdown,
  remember the choice to keep active sessions in the tray or quit, and save final counters before
  exiting. Window position and size are restored, with keyboard shortcuts for common actions.
- **Android lifecycle** - handle Back by dismissing an open dialog or backgrounding active sessions,
  avoid repeated notification-permission prompts, and coordinate the foreground service and its
  notification with running or paused sessions. Safe-area insets, the 125% scale and touch controls
  are retained.
- **Diagnostics and release history** - open local version/platform details, read the changelog and
  check GitHub for a newer stable release on request. Opening the information dialog does not start
  an update check or contact a separate statistics service.
- **Single-file Windows ARM64** - statically link Skia and HarfBuzz into the Native AOT executable,
  matching the single-EXE distribution used on x64. No graphics DLLs are shipped alongside it or
  extracted at startup; Windows rendering remains software-based.
- **Build and validation tools** - add headless build commands, clearer process failures, protected
  output handling and repeatable local validation. Windows/Linux/Android packaging keeps the existing
  output locations; a macOS packaging script and a Windows/Linux/macOS validation workflow are included.

Recent upstream development by [NikolayIT](https://github.com/NikolayIT/RatioMaster.NET) was reviewed
and adapted for this release. This fork retains its tabbed interface and standalone emulation: no
other torrent client needs to be installed, running or inspected.

## 2.0.1

- **Accurate error messages** - a tracker answering with an HTTP error (a Cloudflare 5xx, for instance)
  was reported as "no connection to tracker", which blamed your own network for a failure on the
  tracker's server. The status code is now shown for what it is.
- **qBittorrent URL escaping** - use libtorrent's unreserved-character set for tracker parameters. This does not establish full client equivalence.

## 2.0.0 - re-fork by Freenitial

Full rewrite from WinForms / .NET Framework 4.8 to **Avalonia 12 / .NET 11**.

- **UI rewritten** - dark Fluent interface, MVVM with compiled bindings, tabs for running several
  torrents at once, a live upload graph, and a status line that reports the session state (tracker
  OK / empty swarm / error) with a matching colour on each tab. Layout adapts down to phone width.
- **Pure emulation** - the legacy "read the torrent client's process memory" path is gone, so no
  client needs to be installed or running and none is ever touched. RatioMaster can run alongside a
  real client; if the emulated listening port is already taken it degrades instead of failing.
- **Client catalogue** - compiled definitions for qBittorrent, µTorrent, Transmission and Deluge. Current profile rules and compatibility limits are documented in [README.md](README.md#client-profiles).
- **Engine hardening** - announces are time-bounded, bencode parsing survives truncated files,
  redirects resolve correctly, IPv6 peer lists (BEP 7) are supported, and the engine never
  overwrites your own settings.
- **Portable session** - tabs, speeds and counters are restored on the next launch. Launching a
  second time re-opens the running window instead of starting a competing process.
- **Android support** - the same UI ships as an APK/AAB.
- **One build script** - `Installer\build_RatioMaster_setup.bat` produces a single-file Windows
  executable (Native AOT, Skia statically linked), a win-arm64 zip, Linux AppImages for x86_64 and
  aarch64, and the Android packages.

## RatioMaster.NET_httpsfix (25 Apr) - fork by HdiaSaad

Complete HTTP/HTTPS networking overhaul for Cloudflare and TLS 1.2+ compatibility (branch
`https_fix`, commit `a8f6a6b`).

- **Native HTTPS support (SNI)** - switched to `SslStream` with `AuthenticateAsClient(host)` so the
  Server Name Indication is passed correctly to trackers. Fixes the "plain HTTP" port error and the
  rejection enforced by Cloudflare.
- **.NET 4.8 and TLS upgrade** - moved the project from .NET Framework 4.0 to 4.8 and used
  `SslProtocols.None`, which automatically enables modern cryptography standards (TLS 1.2 and 1.3).
- **Keep-Alive stall fixed (3-minute timeout)** - the `Connection: close` header is now forced on
  emulated requests. Servers such as Nginx or Cloudflare that close the stream return the packet
  instead of freezing the `streamToUse.Read` loop indefinitely under HTTP/1.1.
- **Payload cleanup** - emulated requests now terminate with proper `\r\n\r\n` sequences, avoiding
  400 Bad Request.
- **Housekeeping** - removed the old inaccessible StyleCop analysers from the `.csproj` files, which
  were blocking MSBuild compilation.

## Original project history (NikolayIT)

---=== 0.43 (08-01-2016) ===---
- Global: The program is now open source and the source is available in https://github.com/NikolayIT/RatioMaster.NET
- Global: Program built for .NET Framework version 4.0
- Global: Program information, links and about form updated
- RM: Time displayed in logs can be now adjusted to a 24h format (Thanks to sywesk)
- RM: Added new client emulation: "uTorrent 3.3.2"
- RM: Added new client emulation: "uTorrent 3.3.0"
- RM: Added new client emulation: "uTorrent 3.2.0"
- RM: Added new client emulation: "Transmission 2.82 (14160)"
- RM: Default client is now "uTorrent 3.3.2"
- RM: Proxies fixed for localhost (Thanks to ghost)
- Code: A lot of code refactorings
---=== 0.42 (19-04-2010) ===---
- RM: Program renamed from "NRPG RatioMaster" to "RatioMaster.NET"
- RM: Program and author sites changed to "http://ratiomaster.net" and "http://nikolay.it"
- RM: Added new client emulation: "uTorrent 2.0.1 (build 19078)"
- RM: Added new client emulation: "uTorrent 1.8.5 (build 17414)"
- RM: Added new client emulation: "BitComet 1.20"
- RM: Added new type of clients: "Vuze"
- RM: Added new client emulation: "Vuze 4.2.0.8"
- RM: Added new client emulation: "BitSpirit 3.6.0.200"
- RM: Added new client emulation: "Deluge 1.2.0"
- RM: Default client is now "uTorrent 1.8.5 (build 17414)"
---=== 0.41 (26-08-2008) ===---
- RM: Fixed the memory reader on all Vista systems
- RM: Some very small interface changes
- RM: Some improvements in the version checker
- RM: Added new client emulation: "uTorrent 1.8.0"
- RM: Added new client emulation: "uTorrent 1.8.1-beta(11903)"
- RM: Added new client emulation: "Azureus 3.1.1.0"
- RM: Added new client emulation: "Azureus 3.0.5.0"
- RM: Added new client emulation: "BitComet 1.03"
- RM: Added new type of clients: "BitTorrent"
- RM: Added new client emulation: "BitTorrent 6.0.3 (8642)"
- RM: Added new type of clients: "Deluge"
- RM: Added new client emulation: "Deluge 0.5.8.7"
- RM: Added new client emulation: "Deluge 0.5.8.6"
- RM: Default client is now "uTorrent 1.8.0"
---=== 0.40 (30-01-2008) ===---
- Global: Changed year in program (2008)
- Global: Program built with Visual Studio 2008
- RM: Added new client emulation: "uTorrent 1.7.6"
- RM: Added new client emulation: "uTorrent 1.7.7"
- RM: Added new client emulation: "uTorrent 1.8.0 (8205)"
- RM: Added new client emulation: "Azureus 3.0.4.2"
- RM: Added new client emulation: "BitComet 0.98"
- RM: "Azureus 3.0.3.4" fixed
- RM: Default client is now "uTorrent 1.7.7"
---=== 0.39 (25-11-2007) ===---
- RM: Fixed bugs with numwant and port values
- RM: Fixed bug with BitComet clients
- RM: Added new client emulation: "uTorrent 1.7.5"
- RM: Added new client emulation: "uTorrent 1.8.0 (6415)"
- RM: Added new client emulation: "Azureus 3.0.3.4"
- RM: Added new client emulation: "BitComet 0.93"
- RM: Added new client emulation: "BitComet 0.96"
- RM: Default client is now "uTorrent 1.7.5"
---=== 0.38 (07-09-2007) ===---
- Global: Application optimized (should be little bit faster)
- Global: Application size reduced with 12,6%
- RM: Scroll log box to latest log message
- RM: Added new client emulation: "uTorrent 1.7.4"
- RM: Added new client emulation: "uTorrent 1.7.3"
- RM: Added new client emulation: "Azureus 3.0.2.2"
- RM: Added new client emulation: "BitComet 0.92"
- RM: Added new type of clients: "KTorrent" (thanks to u1)
- RM: Added new client emulation: "KTorrent 2.2.1" (thanks to u1)
- RM: Added new type of clients: "Gnome BT" (thanks to u1)
- RM: Added new client emulation: "Gnome BT 0.0.28-1" (thanks to u1)
- RM: Default client is now "uTorrent 1.7.4"
---=== 0.37 (27-07-2007) ===---
- RM: Fixed possible security issue
- RM: Removed a lot of the old versions of some torrent clients (for less RAM usage)
- RM: A lot of small code optimizations
- RM: Fixed bug with closing sockets
- RM: ABC client bug fixed
- RM: BitComet client bug fixed
- RM: Added new client emulation: "uTorrent 1.7.2"
- RM: Added new client emulation: "BitComet 0.91"
- RM: Default client is now "uTorrent 1.7.2"
---=== 0.36 (15-07-2007) ===---
- RM: Browser control removed
- RM: Menu colors fixed (like standart Windows colors)
- RM: Added new setting: "Close to tray"
- RM: Some small fixes in about form
- RM: Default client is now "uTorrent 1.7.1"
- RM: Program and author sites changed to "http://nrpg.info" and "http://ratiomaster.nrpg.info"
- RM: Added new client emulation: "uTorrent 1.7.1"
- RM: Added new client emulation: "uTorrent 1.7"
- RM: Added new client emulation: "uTorrent 1.7.0-beta(2539)"
- RM: Added new client emulation: "Azureus 3.0.1.6"
- RM: Added new client emulation: "BitComet 0.90"
- RM: Added new type of clients: "BitSpirit"
- RM: Added new client emulation: "BitSpirit 3.1.0.077"
---=== 0.35 (10-05-2007) ===---
- RM: Added new client emulation: "uTorrent 1.7.0-beta(1703)"
- RM: Added new client emulation: "Azureus 3.0.1.2"
- RM: Added new client emulation: "Azureus 3.0.0.8"
- RM: Added new client emulation: "BitComet 0.87"
- RM: Added new client emulation: "BitComet 0.86"
- RM: Added new client emulation: "BitComet 0.85"
---=== 0.34 (17-02-2007) ===---
- RM: Tracker connection problems fixed
- RM: Tracker response bugs fixed
- RM: Some memory optimizations
- RM: Fixed security bug in BitComet (0.80+) emulations
- RM: Default client is now "uTorrent 1.6.1"
- RM: Added new client emulation: "uTorrent 1.6.1"
- RM: Added new client emulation: "BitComet 0.84"
---=== 0.33 (01-02-2007) ===---
- RM: "Finished % bug" is now fixed!
- RM: Some security bugs fixed
- RM: Fixed some bugs when parsing number of peers from the clients
- RM: Now every client have default value for number of peers
- RM: You can select to load torrent file in a new tab or in the current tab when drag&drop
- RM: Added new client emulation: "Azureus 2.5.0.4"
- RM: Added new type of clients: "BitTyrant"
- RM: Added new client emulation: "BitTyrant 1.1"
---=== 0.32 (20-01-2007) ===---
- RM: You can parse values from all running Azureus instances
- RM: Added drag&drop support for torrent files (you can drag&drop one or more files)
- RM: Added drag&drop support for session files (you can drag&drop one or more files)
- RM: Added new stop condition: "When leechers/seeders <"
- RM: When start torrent, program scrape data (not only when update)
- RM: Fixed bugs with "numwant" values
- RM: Fixed bug with finished percent
- RM: Client version rearranged (newer versions are at the top of combo box)
- RM: Added new client emulation: "Azureus 2.5.0.2"
- RM: Added new client emulation: "BitComet 0.82"
---=== 0.31 (05-01-2007) ===---
- Global: Changed year in program (2007)
- Global: New code compilation method
- Global: Added loading screen
- RM: Fixed some errors when parsing peers
- RM: Some fixes in tracker response
- RM: Added new client emulation: "BitComet 0.81"
---=== 0.30 (15-12-2006) ===---
- Global: You can save current tabs session and load it later with all settings!
- Global: You can use browser (in new tab) in NRPG RatioMaster!
- Global: All founded security bugs fixed!
- Main: New main menu (added a lot of useful buttons, new menu color)
- Main: A lot of fixes in tab names and tab orders and
- Main: You can change current tabs name from main menu
- Main: Added release date, IP label and number of tabs lable in the status bar
- RM: New panels interface! Now you can show/hide elements in panel!
- RM: Auto stop when you want (after time, when seeders or leechers < of some number, when uploaded or downloaded > of some value)
- RM: Added "Ignore failure reason" in settings
- RM: Added new parser system for clients data
- RM: A lot of security fixes in TCP Listener!
- RM: Fixed some bugs when send event to tracker
- RM: No more flushing torrents
- RM: Program sets upload speed to 0 and disable random speeds when there is no leechers in current torrent
- RM: Added new item in status bar: "total time"
- RM: You can use ',' and '.' as decimal points in finished box
- RM: Log: now show proxy pass and user correctly
- RM: You can parse values from all BitComet, uTorrent and ABC clients
- RM: Added 2 new types of clients: "BitTornado" and "Burst"
- RM: Added new client emulation: "BitTornado 0.3.17"
- RM: Added new client emulation: "Burst 3.1.0b"
- RM: Added new client emulation: "BitComet 0.79"
- RM: Added new client emulation: "BitComet 0.80"
---=== 0.23 (09-10-2006) ===---
- RM: Now the program can add 'localip' in announce (for BitComet 0.72+ when stopping)
- RM: Added new item in status bar - Local IP
- RM: Parsing values improved
- RM: Added new type of clients: "BTuga"
- RM: Added new client emulation: "BTuga 2.1.8"
- RM: Added new client emulation: "BitComet 0.71"
- RM: Added new client emulation: "BitComet 0.72"
- RM: Added new client emulation: "BitComet 0.73"
- RM: Added new client emulation: "uTorrent 1.6.1-beta(483)"
- RM: Parses peerID, key, port and numwant from running
      - uTorrent 1.6.1 instance
      - BitComet 0.71
      - BitComet 0.72
      - BitComet 0.73
---=== 0.22 (28-08-2006) ===---
- RM: Parsing from torrent clients optimized
- RM: Added new client emulation: "Azureus 2.5.0.0"
- RM: Added new type of clients: "BitLord"
- RM: Added new client emulation: "BitLord 1.1"
- Main: Program size fixed
---=== 0.21 (02-08-2006) ===---
- RM: "Number of peers" returned
- RM: Parses peerID, key, port and numwant from running
      - uTorrent 1.6 instance
      - BitComet 0.70 instance
- RM: Fixed error in BitComet emulations (every time numwant is 100)
- RM: Default numwant is 200
---=== 0.20 (16-07-2006) ===---
- Global: Added new form: AboutForm
- Global: RMForm is now control (RM)
- Global: Code obfuscated, code optimized, all internal
- Global: Removed unused assemblies (for code optimization)
- Main: Supports multiple RatioMasters running in one instance.
- Main: Added Main Form (MDI Container) with fixed size
- Main: Added menu (New, Remove, Settings, Links, About, Exit...)
- Main: Added status bar with version information
- Main: Added TabContainer with all RatioMasters controls
- RM: Automatically parses peer ID and client key from running uTorrent 1.6 instance
- RM: Added new client simulation: BitComet 0.57
- RM: Added option to select to generate new custom values or use current in registry
- RM: Added ability to set non-integer numbers in "Finished" box
- RM: Now you can see peer ID and client key in boxes
- RM: Fixed a lot of bugs in registry
- RM: Fixed error when tracker doesn't support scraping
- RM: Fixed peer ID calculation
- RM: Fixed small bug when parsing float numbers
- RM: Default button fixed
- RM: Removed about tab
- AboutForm: Contains all information from old about tab (added new betatesters)
- NewVersionForm: Fixed some small bugs in GUI
---=== 0.14 (10-07-2006) ===---
- Added: New client emulation: "uTorrent 1.6"
- New: Added information about moofdev in about box
- Fixed: client Azureus 2.4.0.3-beta fixed
- Fixed: Fixed some bugs in save settings and default values
- Changed: Cursors changed
- Changed: Some changes in Interface
- Changed: Default client - "uTorrent 1.6"
- Changed: Default: On next update random speeds is disabled
- Changed: Some changes in about box
---=== 0.13 (01-07-2006) ===---
- Added: New client emulation: "BitComet 0.69"
- Added: New client emulation: "BitComet 0.70"
- Added: New client emulation: "uTorrent 1.6-RC1"
- New: Program save finished percent in registry
- Fixed: Some bugs in request Scrape
- Fixed: Security bug when stopping
- Fixed: Picture in about box is now link to the forum
---=== 0.12 (16-06-2006) ===---
- New: Added status bar with all stats
- Changed: A lot of optimizations in code!
- Changed: Port moved to "Main settings"
- Changed: Lots of UI changes
- Changed: File size, downloaded and uploaded have new format
- Changed: Some changes in "Advanced settings tab"
- Changed: Program resized
- Changed: Torrent ratio pecision = .2
- Fixed: Bug when scraping
- Fixed: Proxy encoding
- Fixed: Web request encoding
- Fixed: Bug: Don't parse custom key and custom peer ID
- Fixed: Security bug
- Fixed: Bugs in tray icon baloon
- Fixed: Now don't start TCP listener when using proxy
- Fixed: Default button bugs
- Fixed: GUI: Tab indexes fixed
- Removed: "stats box" (now in status bar)
- Removed: "stats tab" (unusable)
- Removed: "custom peers" - unusable
- Removed: "custom user agent" - unusable
- Removed: Some items from "about tab"
---=== 0.11 (05-06-2006) ===---
- Added: New client emulation: "BitComet 0.68"
- Added: New client emulation: "2.4.0.3-beta"
- New: Save/load more new settings to/from registry
- Fixed: A lot of minor bugs
- Changed: Default button - added some new default values
- Changed: Interface: some small changes in tabs
---=== 0.10 (15-05-2006) ===---
- Added: New client emulation: "BitComet 0.67"
- Added: New client emulation: "uTorrent 1.51-beta"
- New: Random speeds on next tracker update
- New: Added ability to select remaning work time
- New: Added ability to select random speeds
- New: Added new tab - "Stats"
- New: Added client information in "Stats"
- New: Added more torrent file information
- New: Added ability to save log in file
- New: Added button "View Beta Testers"
- New: Now save/load a lot of new settings to/from registry
- Fixed: Get tracker update interval from tracker
- Fixed: Incorrect hash calculations
- Fixed: Now program send non-integer numbers for up/down
- Fixed: Fully fixed all bugs when exit program
- Fixed: Some bugs in Tcp Listener code
- Fixed: Bug with "Minimize to tray"
- Fixed: A lot of minor bugs
- Changed: Default client: uTorrent(latest stable version)
- Changed: Default button - improved
- Changed: Baloon tip - improved
- Changed: Torrent name moved to "Stats" tab
- Changed: Seeders/Leechers stats moves to "Stats" tab
- Changed: Default: Don't scrape info for more secure
- Changed: Some small changes in interface
---=== 0.09 (04-05-2006) ===---
- Added: New client emulation: "BitComet 0.65"
- Added: New client emulation: "BitComet 0.66"
- New: Save settings in system registry(main settings)
- New: Added Baloon tip in SysTray
- New: Added Option - Show baloon tip - default - false
- New: Added Lable with Torrent ratio (uploaded / downloaded)
- Fixed: Some bugs when change "upload and download speed" fields
- Fixed: Some bugs when getting new version
- Changed: SysTray menu - improved
- Changed: Default button - improved
- Changed: Request Scrap - default - true
- Changed: Default client - "BitComet 0.66"
---=== 0.08 (18-04-2006) ===---
- Added: New client emulation: "BitComet 0.64"
- Added: New client emulation: "uTorrent 1.42-beta"
- New: Added "default button" in Advansed settings
- Fixed: Finished lable now integer (in %)
- Fixed: Sending "completed" event to tracker
- Fixed: A lot of minor bugs
- Fixed: Encoding fixed
- Changed: Added pc info in log
- Changed: Request Scrap - default - false
- Changed: Default client - "BitComet 0.64"
---=== 0.07 (12-04-2006) ===---
- Added: New client emulation: "Azureus 2.4.0.2"
- New: When select client - 1) select client 2) select client version
- New: Added info for original author
- Changed: MORE info in Log
- Changed: Added time to log
- Changed: A lot of changes in "About"
- Fixed: Error when press Exit or Close
- Fixed: Error in Scrape Info
- Fixed: Bug in log - don't disable logging
- Fixed: Next items when [tab] pressed
- Fixed: A lot of minor bugs
- Removed: Text box with latest news - not nessesery
- Removed: Text box with latest main news - not nessesery
- Removed: Auto test for latest beta version
---=== 0.06 (07-04-2006) ===---
- New: Now can change upload and download speed by changing their fields
- New: Text box with latest news about NRPG RatioMaster
- New: Text box with latest main news about NRPG RatioMaster
- New: Text box with latest beta version
- New: Added link to "NRPG Forum"
- Changed: When new version - new form
- Changed: When start - Non-editable items - Read only
- Changed: Tracker - no more read only
- Changed: All buttons - bolded
- Changed: Some interface changes
- Changed: Some changes in "About box"
- Fixed: Bug in Torrent size (now in KB)
- Fixed: Some minor bugs
---=== 0.05 (03-04-2006) ===---
- Added: New client emulation: "ABC 3.1"
- Added: New client emulation: "BitComet 0.63"
- Added: New client emulation: "uTorrent 1.5"
- New: Added SysTray icon
- New: Added context menu for SysTray icon ("Restore", "EXIT")
- New: In Options: added option: on minimize hide to tray
- New: New info for torrent: torrent size
- New: New info for torrent: torrent name
- Changed: HASH info - read only
- Changed: Browse button: smaller and bolded
- Changed: Default client - "BitComet 0.63"
---=== 0.03 (31-03-2006) ===---
- Changed: Some Torrent Emulation changes in source
- Changed: "Torrent Clients box" now sorted
- Fixed: Bug in "Finished lable" - show uploaded instead of downloaded
- Fixed: Bug that don't stop "NRPG RatioMaster" from process
- Fixed: Bug in "Remote Version lable" - show current version instead of remote version
---=== 0.02 (28-03-2006) ===---
- New: "Finished lable" now update every second
- Removed: Microsoft.ReportViewer.Common.dll
- Removed: Microsoft.ReportViewer.ProcessingObjectModel.dll
- Removed: Microsoft.ReportViewer.WinForms.dll
- Fixed: Some corrections in version checker
---=== 0.01 (25-03-2006) ===---
- First Release
