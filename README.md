# RatioMaster.NET

A standalone BitTorrent tracker simulator: it reports the upload and download figures you choose to a tracker, as a real client would. No torrent client has to be installed or running. Built with Avalonia 12 and .NET 11.

![RatioMaster.NET](screenshot.png)

- [Download](#download)
- [Quick start](#quick-start)
- [How sessions behave](#how-sessions-behave)
- [Settings and files](#settings-and-files)
- [Client profiles](#client-profiles)
- [Building and contributing](#building-and-contributing)
- [Credits](#credits)

## Download

[Latest release](https://github.com/Freenitial/RatioMaster.NET_2.0/releases/latest)

| Platform | Package |
|---|---|
| Windows 10 / 11, x64 and ARM64 | One signed EXE, nothing to install |
| Linux x86_64 and aarch64 (glibc 2.35 or later) | AppImage |
| Android 7 or later | APK |
| macOS, Intel and Apple silicon | [Build it on a Mac](Docs/BUILDING.md#macos) |

## Quick start

1. Load a `.torrent` with **Browse…**, by drag and drop or by its path. Several files, a folder (**Folder…**) or files given on the command line open one tab each.
2. Choose the client to imitate and the upload and download speeds, in **MiB/s** (1 MiB = 1,048,576 bytes).
3. Choose when to stop, then press **START**.

| Shortcut | Action |
|---|---|
| Ctrl+O, Ctrl+Shift+O | Open torrents, open a folder of torrents |
| Ctrl+T, Ctrl+W | New tab, close the tab |
| Ctrl+Tab, Ctrl+Shift+Tab | Next tab, previous tab |
| Ctrl+Enter | Start, pause or resume |
| Ctrl+. | Stop |
| F5 | Manual update (asks for confirmation) |
| Ctrl+Shift+C | Copy the hash |
| Escape, or Back on Android | Close the topmost panel |

On macOS, use Command instead of Ctrl, except with Tab.

The interface exists in 42 languages. It follows the system language, and the **ⓘ** panel selects another one at once.

## How sessions behave

Each tab has its own torrent, identity, counters and schedule.

**Counters.** Announces report the transfer of the current session, like a restarted client. The status bar keeps the totals: *Downloaded* counts only what RatioMaster downloaded, *Done* shows the completion. *Finished (%)* follows the progress reached, so the next start resumes it exactly; a value you type is used as typed. Nothing is counted while the computer sleeps.

**Pauses.** Pausing keeps the identity and the scheduled updates. The upload also pauses by itself while nobody could download from you: the tracker reports no leecher, or only this session's own download. It resumes with the next announce that shows one.

**Port.** Like a real client, all tabs of one client share one listening port. It is drawn once from that client's usual range, checked and saved; tabs behind different proxies keep separate ports. Leave *Port* and *Peers* empty for these automatic values, or type one for a single tab.

**Incoming peers.** With *Use TCP listener*, peers that connect get the answer the imitated client would give, encrypted or not. No block of the torrent is ever sent.

**The same torrent twice.** A torrent already open for the same tracker is reported, and a second session for it is refused: the tracker would see two peers of one account.

**Tracker answers**

| The tracker… | RatioMaster… |
|---|---|
| does not answer, or answers with an error page | tries again after 1 minute, then waits twice as long each time, up to 30 minutes |
| refuses the torrent (`failure reason`) | stops the tab and shows the reason |
| refuses a `completed` sent too early | sends it again, up to three times |
| refuses a scrape | stops asking for scrapes, nothing else |
| asks for a longer interval | respects it, up to one week |

A pending `completed` is sent before `stopped`, and `stopped` only goes to a tracker that accepted `started`. Announces are never more frequent than those of the imitated client, and a manual update waits for the tracker's minimum interval.

**Quitting.** Closing the window or shutting the computer down saves the counters and tells the trackers that the sessions stopped.

**Android 17.** Local trackers, local proxies and peers of the local network need the *Nearby devices* permission, requested when a session needs it. Public trackers work without it.

## Settings and files

| Platform | Location |
|---|---|
| Windows, Linux | Beside the executable or the AppImage; in the user's application data if that folder is read-only |
| macOS | `RatioMaster` in the user's application support folder |
| Android | Private storage of the application |

| File | Contents |
|---|---|
| `ratiomaster.session`, `.bak` | Tabs, settings, counters, and the previous version of the same file |
| `ratiomaster.session.damaged-…` | A session file that could not be read, set aside instead of being overwritten |
| `clients.json` | Optional, written by you: [custom client profiles](Docs/CLIENT_PROFILES.md#custom-profiles) |
| `errors.log` | Unexpected errors, useful in a bug report. It can contain file names |

A private copy of each opened `.torrent` is kept in the user's application data, so a tab comes back even if the original was moved or deleted. Proxy passwords are saved as plain text in the session file.

The **…** menu of the terminal filters, copies and follows the log. *Clear* empties the terminal and the graph, never the counters. *Set defaults* keeps the torrent, its counters and the other tabs.

The **ⓘ** panel shows the version, the changelog and the language, and checks GitHub for a newer version only when you ask.

## Client profiles

| Client | Versions | Listening port |
|---|---|---|
| qBittorrent | **5.3.1** (default), 5.2.4, 5.2.3, 5.1.4, 5.1.0, 5.0.3, 4.6.7, 4.6.5 | 1024–65535 |
| µTorrent | 3.6.0 build 47254 | 10000–64999 |
| Transmission | 4.1.5, 4.1.3, 4.0.6 | 51413 |
| Deluge | 2.2.0 and 2.1.1, with the libtorrent versions of the official installers | 49152–65524 |
| BitTorrent | 7.11.0 build 47255 | 10000–64999 |

v1, v2 and hybrid torrents are supported. Pure v2 torrents need a profile based on libtorrent 2: qBittorrent or Deluge. A saved tab whose version is no longer offered moves to the current version of the same client.

What each profile reproduces, where the facts come from and how to add your own: [Docs/CLIENT_PROFILES.md](Docs/CLIENT_PROFILES.md). Matching requests byte for byte is no guarantee that a tracker will not notice.

## Building and contributing

```sh
dotnet run --project RatioMaster.App
```

This needs the .NET SDK named in `global.json`. Packaging, tests and translations are described in [Docs/BUILDING.md](Docs/BUILDING.md).

## Credits

MIT, see [LICENSE](LICENSE). RatioMaster.NET was created by [NikolayIT](https://github.com/NikolayIT/RatioMaster.NET), with HTTPS/TLS work by [HdiaSaad](https://github.com/HdiaSaad). This fork is maintained by Freenitial; it follows the original project and reimplements the improvements that suit it, with thanks to NikolayIT.

[CHANGELOG.md](CHANGELOG.md) has the full history, [RELEASE_NOTES.md](RELEASE_NOTES.md) the current version.
