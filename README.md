<p align="center"><img src="src/Purgia.Wpf/Assets/purgia.png" width="96" alt="Purgia"></p>

# Purgia

[![Build & test](https://github.com/LUKICSLA/Purgia/actions/workflows/ci.yml/badge.svg)](https://github.com/LUKICSLA/Purgia/actions/workflows/ci.yml)
[![VirusTotal check](https://github.com/LUKICSLA/Purgia/actions/workflows/virustotal.yml/badge.svg)](https://github.com/LUKICSLA/Purgia/actions/workflows/virustotal.yml)
[![Latest release](https://img.shields.io/github/v/release/LUKICSLA/Purgia)](https://github.com/LUKICSLA/Purgia/releases/latest)
[![Stable downloads](https://img.shields.io/endpoint?url=https%3A%2F%2Flukicsla.github.io%2FPurgia%2Fdownloads-stable.json)](https://github.com/LUKICSLA/Purgia/releases/latest)
[![Nightly downloads](https://img.shields.io/endpoint?url=https%3A%2F%2Flukicsla.github.io%2FPurgia%2Fdownloads-nightly.json)](https://github.com/LUKICSLA/Purgia/releases)
[![License: GPL v3](https://img.shields.io/badge/license-GPL--3.0-blue)](LICENSE)

A free, open source disk cleaner for Windows 10 and 11. It cleans up junk, shows what takes up space, uninstalls programs completely, recovers deleted files, looks after your disks and erases data for good.

**[Download](https://github.com/LUKICSLA/Purgia/releases/latest)** | **[Website](https://lukicsla.github.io/Purgia/)** | **[Wiki](https://github.com/LUKICSLA/Purgia/wiki)** | **[Report a bug](https://github.com/LUKICSLA/Purgia/issues/new/choose)**

## Features

| | What it does |
|---|---|
| **[Cleaning up](https://github.com/LUKICSLA/Purgia/wiki/Cleaning-Up)** | Clears the cache and temporary files of Windows, browsers, apps, games and developer tools. Say how many GB you need and Purgia finds the safest way to free them. Also fixes broken registry entries, with a backup. |
| **[Finding space](https://github.com/LUKICSLA/Purgia/wiki/Finding-Space)** | Disk analyzer with a map, large files, duplicates and similar photos, old downloads, build output, empty folders. Can also compress a folder, move it to another drive or keep cloud files online only. |
| **[Speed](https://github.com/LUKICSLA/Purgia/wiki/Speed)** | Manages startup programs, puts background apps to sleep, shows and frees memory. |
| **[Programs and drivers](https://github.com/LUKICSLA/Purgia/wiki/Programs-and-Drivers)** | Uninstalls programs with their leftovers, updates programs and drivers, removes old driver versions, lists browser extensions. |
| **[Getting files back](https://github.com/LUKICSLA/Purgia/wiki/Getting-Files-Back)** | Recovers deleted files from NTFS, FAT and exFAT, also from damaged drives and lost partitions. Finds older versions of files and unsaved documents. |
| **[Drives and Windows](https://github.com/LUKICSLA/Purgia/wiki/Drives-and-Windows)** | Disk health with warnings, speed and surface test, defragmentation, Windows maintenance tools. |
| **[Metadata privacy](https://github.com/LUKICSLA/Purgia/wiki/Metadata-Privacy)** | Removes the location from photos and names from PDF and Office files. |
| **[Secure erase](https://github.com/LUKICSLA/Purgia/wiki/Secure-Erase)** | Overwrites files, free space, partitions or whole disks so they can't be recovered. |
| **[Automation](https://github.com/LUKICSLA/Purgia/wiki/Settings-and-Automation)** | Scheduled cleanup, monitoring from the tray, right-click menu, command line. |

New to Purgia? Read [Getting started](https://github.com/LUKICSLA/Purgia/wiki/Getting-Started), or press F1 in the app for help with the current page.

## Download

You need 64-bit Windows 10 (1607 or newer) or Windows 11. You don't need to install .NET.

| File | Good for |
|---|---|
| `Purgia-win.msi` | Most people. Installs to Program Files, Windows asks for permission |
| `Purgia-win-Setup.exe` | No administrator rights. Installs just for you |
| `Purgia-win-Portable.zip` | No installation. Unpack it and run `Purgia.exe` |

Get them from the [latest release](https://github.com/LUKICSLA/Purgia/releases/latest). All three update themselves. More in [Installation](https://github.com/LUKICSLA/Purgia/wiki/Installation).

> [!NOTE]
> Purgia is not code-signed yet, so Windows SmartScreen may warn you. Click **More info**, then **Run anyway**. You can [check your download](https://github.com/LUKICSLA/Purgia/wiki/Installation#windows-warns-me) first.

## Safety

- You see what was found before anything is deleted, unless you turn on automatic cleanup.
- Windows, Program Files, your profile, Documents and other important folders are never deleted as a whole.
- Purgia never follows links out of the folder it is cleaning.
- Folders you exclude are never deleted.
- Tools such as Large files and Duplicates use the Recycle Bin by default. Cleanup and Secure erase delete for good.
- Registry entries are backed up before every fix.

All the rules are in [Safety and your data](https://github.com/LUKICSLA/Purgia/wiki/Safety-and-Your-Data).

## Privacy

No account, no ads, no telemetry. Purgia goes online only for updates: GitHub for its own, Windows Update and NVIDIA for drivers, winget for programs and the PowerShell Gallery if you install the winget module. [What goes online and when](https://github.com/LUKICSLA/Purgia/wiki/Safety-and-Your-Data#what-goes-online)

## Building

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
dotnet build Purgia.sln -c Release
dotnet run --project src\Purgia.Wpf
```

C#, WPF, no NuGet packages except Velopack. The wiki has more for developers: [Building](https://github.com/LUKICSLA/Purgia/wiki/Building), [Architecture](https://github.com/LUKICSLA/Purgia/wiki/Architecture), [Extending Purgia](https://github.com/LUKICSLA/Purgia/wiki/Extending-Purgia), [Testing](https://github.com/LUKICSLA/Purgia/wiki/Testing) and [Releases](https://github.com/LUKICSLA/Purgia/wiki/Releases).

Want to help? Read [CONTRIBUTING.md](CONTRIBUTING.md). Found a security problem? Follow [SECURITY.md](SECURITY.md).

## Support

If Purgia is useful to you, you can support it on [Ko-fi](https://ko-fi.com/lukicsla).

## License

Copyright (C) 2026 Lukáš "LUKI" Maár

[GNU General Public License v3.0](LICENSE). Purgia comes with **no warranty**.
