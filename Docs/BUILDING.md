# Building RatioMaster.NET

One project, `RatioMaster.App`, produces every version. `DesktopRid` selects the desktop platform and `IncludeAndroid=true` the Android one.

## Requirements

- The .NET SDK named in [`global.json`](../global.json) (11.0.101, or a later 11.0.1xx).
- Windows EXE: the Visual Studio C++ build tools, for x64 and ARM64 as needed.
- Android: the .NET `android` workload, a JDK and the Android SDK.
- Linux: an Ubuntu 22.04 environment, see [below](#linux).

```sh
dotnet run --project RatioMaster.App
```

| Dependency | Version | Note |
|---|---|---|
| Avalonia | 12.1.6 | |
| SkiaSharp | 3.119.4 | The version Avalonia is built for; SkiaSharp 4 is not compatible |
| Optris.StaticGraphics.Avalonia.Software | 3.119.4.3 | Skia and HarfBuzz linked into the Windows EXE |
| CommunityToolkit.Mvvm | 8.4.2 | |

Keep `UseOptimizedPublish` off in `Directory.Build.props`: the optimized publishing of .NET 11 skips Avalonia's XAML compilation, and the published window would not open.

## Windows builder

`Installer\build_RatioMaster_setup.bat` opens a graphical builder that can install the missing tools. From a terminal or a script:

```bat
Installer\build_RatioMaster_setup.bat --headless --winx64 --winarm64 --apk --linux
```

| Option | Effect |
|---|---|
| `--winx64`, `--winarm64`, `--apk`, `--linux` | Packages to build |
| `--aab` | Android App Bundle |
| `--aot` | Bare x64 executable, no packaging |
| `--check-tools` | Checks the tools without building |
| `--nosign` | Leaves the Windows files unsigned |
| `--headless` | No window, no elevation prompt, no tool installation |

**Signing the EXE.** The builder signs with the code-signing certificate of the current user (SHA-256, RFC 3161 timestamp). If the key is on a hardware token, the token's own driver handles the PIN. `RM_SIGN_THUMBPRINT` chooses between several certificates. `Installer/Scripts/Sign_WindowsExecutables.ps1` signs existing files, and checks them with `-VerifyOnly`. Compute checksums after signing.

**Signing the APK.** Set `RM_ANDROID_KEYSTORE`, `RM_ANDROID_KEYSTORE_PASS`, `RM_ANDROID_KEY_ALIAS` and `RM_ANDROID_KEY_PASS`. Without them a debug key is used, which Google Play refuses.

## Linux

AppImages are compiled on Ubuntu 22.04, so that they run with glibc 2.35 and later. A newer distribution would require a newer glibc.

```sh
bash Installer/Scripts/package_linux.sh linux-x64
bash Installer/Scripts/package_linux.sh linux-arm64
```

The Windows builder uses the WSL distribution `Ubuntu-22.04`, or the one named in `RM_WSL_DISTRO`. To prepare it:

```powershell
wsl --install -d Ubuntu-22.04 --no-launch
```

Then, inside it, as root:

```sh
apt-get update
apt-get install clang zlib1g-dev desktop-file-utils file curl gcc-aarch64-linux-gnu binutils-aarch64-linux-gnu
curl -fsSL https://dot.net/v1/dotnet-install.sh | bash -s -- --version 11.0.101 --install-dir /root/.dotnet
```

The script checks the architecture and the glibc requirement of everything it packages, then runs the result when the machine can. The AppImage tools have fixed versions and checksums; the Linux script downloads them, the headless Windows builder expects them in the cache. When a tool is missing, a self-contained archive clearly named as such is produced instead; a compilation error stops the packaging.

## macOS

With the Xcode command-line tools:

```sh
bash Installer/Scripts/package_macos.sh osx-arm64
bash Installer/Scripts/package_macos.sh osx-x64
```

This creates the application, a ZIP and its checksum. The signature is local (*ad hoc*), neither Developer ID nor notarized. An existing application is not overwritten.

## Folders

| Folder | Contents |
|---|---|
| `RatioMaster.App` | The application |
| `Tests` | Self-tests, compiled into Debug desktop builds only |
| `Installer/Scripts`, `Installer/Data`, `Installer/Tests` | Packaging scripts, their data and their tests |
| `Installer/Output` | Finished packages and checksums |
| `artifacts` | Everything generated: `bin`, `obj`, `publish`, `logs` |

Inside `RatioMaster.App`:

| Folder | Contents |
|---|---|
| `Engine` | One session: announces, HTTP and UDP trackers, proxies, answers to peers |
| `BitTorrent` | Reading of .torrent files and tracker answers |
| `Models` | Client profiles and their identities |
| `Services` | Session file, private torrent copies, ports, updates, notifications |
| `ViewModels`, `Views` | Tabs and window |
| `Localization` | Texts and translations |

An application started from a build folder saves its session there: check for a `ratiomaster.session` before emptying it.

## Tests

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\Installer\Scripts\validate_RatioMaster.ps1
```

On Linux and macOS, run the same script with `pwsh`. It builds the Debug version, then runs three suites with local fixtures only: engine and protocols (`--selftest`), interface (`--ui-selftest`) and native libraries (`--runtime-selftest`). Logs go to `artifacts/logs/validation`. GitHub runs it on Windows, Linux and macOS at each push.

`--runtime-selftest` also exists in published versions. No test replaces a trial on a real Android device or a Mac.

`Tests/RequestGoldens.txt` holds the exact requests and handshakes of every profile. A difference changes what trackers see and must be deliberate:

```sh
RatioMaster.NET --write-request-goldens Tests/RequestGoldens.txt
```

## Translations

English texts are in `RatioMaster.App/Localization/Strings*.cs`; each other language is a JSON file in `RatioMaster.App/Localization/Languages`. `RatioMaster.NET --export-strings en.json` (Debug version) writes the English reference. The self-tests require every key in every language, with the same `{0}` placeholders, and check that no text is cut or overlaps another one, down to the width of a small phone.

To add a language, add its JSON file, then name it in:

- `RatioMaster.App/Localization/Language.cs`
- `RatioMaster.App/Resources/xml/locales_config.xml` (Android)
- the list in `Installer/Scripts/package_macos.sh`
- a `Comment[…]` line in `Installer/Data/RatioMaster.desktop`
