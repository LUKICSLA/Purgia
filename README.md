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

<<<<<<< Updated upstream
- **Stable** (default) - the published releases above.
- **Nightly** - the [Nightly workflow](.github/workflows/nightly.yml) runs every night at 02:23 UTC and, when `main`
  has new commits since the last nightly, publishes a GitHub **pre-release** (no draft, no manual step) in the Velopack
  channel `nightly`, versioned as the next patch, e.g. `1.0.8-nightly.20261208.15`. Only the last 10 nightlies are kept.
  Run it by hand from Actions › Nightly (tick *force* to build without new commits).

Users pick the channel in Settings › Purgia updates › Update channel. Stable copies never see nightly builds;
switching from Nightly back to Stable offers the newest stable version even though it is lower.

#### VirusTotal check

After every nightly, release and promotion [VirusTotal](.github/workflows/virustotal.yml) checks the published installers and portable zip and
lists the engines that report them in the run's summary; Actions › VirusTotal checks any release by hand. It needs the repository secret
`VT_API_KEY` (free key from virustotal.com). It fails only when Microsoft Defender or at least 4 engines report a file or a file could not be checked, and never blocks a release.

#### Promote a nightly to stable

Actions › [Promote nightly to stable](.github/workflows/promote.yml) › **Run workflow** releases what is in the newest nightly (or in the
one you enter) as the next stable version - no version change and no tag needed. It builds **exactly the commit** of that nightly, so
newer commits on `main` stay out; only the version number and the update channel inside the packages differ. The number is the nightly's
own without the suffix (`1.0.11-nightly.20261224.15` -> `1.0.11`). It is refused when that commit is stable already or when the current
stable version has changes the nightly lacks. *Dry run* only builds the packages. The release is **published right away**.

The update source is set in `UpdateService.RepoUrl` (`https://github.com/LUKICSLA/Purgia`, must be public).
Uninstalling removes the context menu, the scheduled tasks and the monitor autostart. Settings in `%AppData%\Purgia` and the logs, registry
backups, activity and analyzer snapshots in `%LocalAppData%\PurgiaData` stay. They must not be in `%LocalAppData%\Purgia`: `Setup.exe` deletes that
whole folder when it is run again or uninstalled. Data of versions up to 1.0.15 is moved from there at the first start.

A newer `.msi` run over an installed one uninstalls the old version first, and with it the scheduled tasks. The uninstall notes them in
`%AppData%\Purgia\removed-tasks.txt`; the next start creates the automatic cleanup again and offers to turn the weekly defragmentation back on.

#### Program Files and older versions

Copies installed by `Setup.exe` (all versions up to 1.0.13) update as before, from the same packages. After the update Purgia offers once to move
to Program Files; declining changes nothing. The move installs the `.msi` of the same version, and the first start from Program Files takes over the scheduled
cleanup, menus and shortcuts and removes the old program. Settings, logs, backups and history stay.

An update in Program Files is downloaded by a Purgia running as administrator straight into Program Files (`AllUsersInstall.cs`), never taken from a
user folder, where another program could exchange it. That is also why switching from Nightly to Stable there waits for a newer stable version.

`tools\test-install.ps1` tests the whole way from the released version (Windows Sandbox and GitHub Actions only: it installs and removes Purgia for real).

## Structure

```
src/Purgia.Core          - logic (no UI): cleanup rules, safe walking, deletion, analyzer, finders, recovery, carving, defrag, system tools
src/Purgia.Wpf           - WPF interface (MVVM without libraries)
tests/…SmokeTests        - core smoke tests, one file per area
tests/…Recovery.NtfsTest - recovery integration test on real NTFS, FAT32 and exFAT images
tools/release.ps1        - Velopack packaging and upload
installer/               - pictures and texts of the .msi installer; tools/installer-art.ps1 draws the pictures from art.html
tools/*.ps1              - checks before a push, clean start, status of the channels, self-test
tools/find-nightly.ps1   - picks and checks the nightly to promote
web/                     - website (GitHub Pages, deployed by .github/workflows/pages.yml)
.github/workflows        - CI (build + tests), release, nightly and promote workflows
```

Add a new cleanup category in `src/Purgia.Core/Cleaning/CategoryCatalog.cs` (Id, group, name and target folders are enough).
Add a new carving format as a class in `src/Purgia.Core/Recovery/Carving` (header test + length from the file structure) and a line in `CarveFormats`.

## Notes

- **Blue screen in bindflt.sys (0x50):** on some Windows 11 24H2+ PCs a bug in the Bind Filter driver can crash the system during intensive parallel directory walking. Purgia therefore scans with one thread by default and does not enter virtualized folders (WindowsApps, Windows Sandbox, containers). Both can be changed in Settings. The fast scan of NTFS drives does not walk folders at all.
- Analyzer sizes are logical file sizes; WinSxS contains hard links, so the Windows folder may appear larger than it really is.
- Deep scan reassembles fragments that follow each other in free space; fragments stored in reverse order cannot be joined without file-system metadata (the integrity check then marks the file as damaged).
- Secure erase on SSDs: the drive moves data internally (wear leveling), so overwriting a file or the free space cannot reach every old copy. Purgia sends TRIM afterwards, which makes the drive erase the freed blocks itself; erasing the whole disk, the manufacturer's secure erase tool or BitLocker give the strongest guarantee. Files compressed by Windows are unpacked to a new place first, so their old data can stay in the free space until that is erased too. On hard drives one verified pass (NIST SP 800-88, the default) is as safe as 35 Gutmann passes.
- Settings: `%AppData%\Purgia\settings.json` (the previous version is kept as `settings.json.bak` and used when the file gets damaged).

---
=======
If Purgia is useful to you, you can support it on [Ko-fi](https://ko-fi.com/lukicsla).
>>>>>>> Stashed changes

## License

Copyright (C) 2026 Lukáš "LUKI" Maár

[GNU General Public License v3.0](LICENSE). Purgia comes with **no warranty**.
