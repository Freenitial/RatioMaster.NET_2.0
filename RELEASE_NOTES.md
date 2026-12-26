# RatioMaster.NET 2.4.0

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
