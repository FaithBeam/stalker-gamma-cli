# stalker-gamma-cli

_stalker-gamma-cli_ installs and updates Stalker Anomaly and the [G.A.M.M.A.](https://github.com/Grokitach/Stalker_GAMMA) mod pack from the command line on Windows, Linux and macOS.

## Features

- Install and update Stalker Anomaly and GAMMA
- [Resume](https://github.com/FaithBeam/stalker-gamma-cli/wiki/Advanced#resume-a-failed-install) failed installs and updates
- [Offline installs](https://github.com/FaithBeam/stalker-gamma-cli/wiki/Offline-Install) from a cache archive
- [Multiple install profiles](https://github.com/FaithBeam/stalker-gamma-cli/wiki/Advanced#multiple-profiles), e.g. stable and testing
- Manage Mod Organizer 2 profiles and mods
- [Anomaly mirror](https://github.com/FaithBeam/stalker-gamma-cli/wiki/Anomaly-Mirror) that extracts about 9× faster
- [Get past ModDB's Cloudflare challenge](https://github.com/FaithBeam/stalker-gamma-cli/wiki/Stalker-GAMMA-Server) (experimental)
- [Prune outdated addons](https://github.com/FaithBeam/stalker-gamma-cli/wiki/Advanced#freeing-up-cache-space) from your cache
- [Machine-readable JSON output](https://github.com/FaithBeam/stalker-gamma-cli/wiki/Json-Output) for GUI wrappers

## Install

A full install needs about **150 GB** of free space.

| OS      | Install the CLI                                                                                      | Guide                                                                                  |
| ------- | ---------------------------------------------------------------------------------------------------- | -------------------------------------------------------------------------------------- |
| Windows | `choco install stalker-gamma`                                                                        | [Windows Install](https://github.com/FaithBeam/stalker-gamma-cli/wiki/Windows-Install) |
| Linux   | `yay -S stalker-gamma-cli-bin` or the AppImage from [Releases](https://github.com/FaithBeam/stalker-gamma-cli/releases) | [Linux Install](https://github.com/FaithBeam/stalker-gamma-cli/wiki/Linux-Install)     |
| macOS   | `brew tap faithbeam/stalker-gamma && brew install --cask stalker-gamma`                              | [macOS Install](https://github.com/FaithBeam/stalker-gamma-cli/wiki/MacOS-Install)     |

Or use an install script. It downloads the CLI from the latest release, creates a profile and runs `full-install`, all in `~/gamma`:

```bash
# Linux and macOS
curl -fsSL https://raw.githubusercontent.com/FaithBeam/stalker-gamma-cli/master/scripts/install.sh | sh
```

```powershell
# Windows
irm https://raw.githubusercontent.com/FaithBeam/stalker-gamma-cli/master/scripts/install.ps1 | iex
```

To install somewhere else, or to update stalker-gamma and GAMMA later, download [the script](scripts) and run it with options:

```bash
# Linux and macOS
sh install.sh --dir <path>
sh install.sh --update
```

```powershell
# Windows
powershell -ExecutionPolicy Bypass -File .\install.ps1 -Dir <path>
powershell -ExecutionPolicy Bypass -File .\install.ps1 -Update
```

An update also needs the `--dir` (`-Dir`) of an install that's somewhere else. It keeps your `user.ltx` and MCM settings. Running the script again without `--update` (`-Update`) resets them.

`sh install.sh --help` and `Get-Help .\install.ps1 -Detailed` list the options.

The guides cover creating a profile, running `full-install`, and setting up Wine/Proton or a Sikarugir bottle on Linux and macOS.

## Update

After a full install, check for and apply updates:

```bash
stalker-gamma update check
stalker-gamma update apply --preserve-user-settings --preserve-mcm-settings
```

The switches keep your `user.ltx` (hotkeys, graphics) and MCM settings. See [Advanced](https://github.com/FaithBeam/stalker-gamma-cli/wiki/Advanced) for details.

## Documentation

The [wiki](https://github.com/FaithBeam/stalker-gamma-cli/wiki) has everything else:

- **Install:** [Windows](https://github.com/FaithBeam/stalker-gamma-cli/wiki/Windows-Install) · [Linux](https://github.com/FaithBeam/stalker-gamma-cli/wiki/Linux-Install) · [macOS](https://github.com/FaithBeam/stalker-gamma-cli/wiki/MacOS-Install) · [Offline Install](https://github.com/FaithBeam/stalker-gamma-cli/wiki/Offline-Install) · [Create Offline Install](https://github.com/FaithBeam/stalker-gamma-cli/wiki/Create-Offline-Install)
- **Usage:** [Commands](https://github.com/FaithBeam/stalker-gamma-cli/wiki/Commands) · [Advanced](https://github.com/FaithBeam/stalker-gamma-cli/wiki/Advanced) · [Anomaly Mirror](https://github.com/FaithBeam/stalker-gamma-cli/wiki/Anomaly-Mirror) · [Stalker GAMMA Server](https://github.com/FaithBeam/stalker-gamma-cli/wiki/Stalker-GAMMA-Server) · [FSR Upscaling](https://github.com/FaithBeam/stalker-gamma-cli/wiki/FSR-Upscaling) · [Steam Deck / Potato Mode](https://github.com/FaithBeam/stalker-gamma-cli/wiki/FPS-Config-%7C-Steam-Deck-%7C-Potato-Mode-Modlist)
- **Developers:** [JSON Output](https://github.com/FaithBeam/stalker-gamma-cli/wiki/Json-Output)

Run `stalker-gamma --help`, or `--help` on any command, to see the commands and options for your installed version.

## Troubleshooting

See [Troubleshooting](https://github.com/FaithBeam/stalker-gamma-cli/wiki/Troubleshooting). If an install fails partway, rerun the same command with `--resume`.

When reporting a bug, include your logs (`stalker-gamma debug logs` opens the folder), the command you ran, and the output of `stalker-gamma --version`.

## Development

### Requirements

- .NET 10 SDK
- Native dependencies in `stalker-gamma-cli/bin/Debug/net10.0/`:
  - `libcurl-impersonate` (`.dll`, `.so` or `.dylib`) and `cacert.pem` next to the executable
  - `resources/7z.so` (`resources/7z.dll` on Windows), the 7-Zip library. Linux and macOS builds compile it from the 7-Zip source, so they need `make` and a C/C++ compiler (gcc/g++ on Linux, Xcode command line tools on macOS)

The easiest way to get these is to run your platform's build below once, then copy them from its output folder.

On Linux and macOS the system's copies are used when these aren't bundled, which is what distro packages need: `cacert.pem` falls back to the system CA bundle (e.g. `/etc/ssl/certs/ca-certificates.crt`), and `resources/7z.so` to a `7z.so` next to the executable, on the library search path or where 7-Zip packages install it (e.g. `/usr/lib/7zip/7z.so`). It must be 7-Zip 23 or later, not p7zip. Set `STALKER_GAMMA_7Z_PATH` to use a specific 7-Zip library.

### Build

| Platform | Commands                       | Output                                   |
| -------- | ------------------------------ | ---------------------------------------- |
| Windows  | `cd build/win; build.bat`      | `build/win/build/stalker-gamma-cli`      |
| Linux    | `cd build/linux && make build` | `build/linux/build/stalker-gamma-cli`    |
| macOS    | `cd build/mac && make build`   | `build/mac/build/stalker-gamma-cli`      |

### Test

```sh
dotnet test
```

The unit tests need nothing else. `Stalker.Gamma.IntegrationTests` installs a small fake GAMMA offline, through the installer and through the CLI, so it needs the 7-Zip library: it uses the one in your platform's build output or `stalker-gamma-cli/bin/Debug/net10.0/resources/`, or the path in `STALKER_GAMMA_7Z_PATH`. Without one, those tests are skipped.

The CLI keeps its settings and logs in a `stalker-gamma` folder in your user's app data folder. Set `STALKER_GAMMA_APPDATA` to use another folder, e.g. to try changes without touching your own profiles. The integration tests run the CLI this way.
