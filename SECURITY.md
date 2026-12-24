# Security Policy

Purgia deletes files, edits the registry and can run as administrator, so reports of security problems are very welcome.

## Supported versions

| Version | Security fixes |
|---|---|
| Latest stable release | Yes |
| Latest nightly build | Yes |
| Older versions | No, please update first |

Fixes come out as a new version and are not added to older ones. You can see your version and update in Settings › Purgia updates,
or download the latest one from [Releases](https://github.com/LUKICSLA/Purgia/releases).

## Reporting a vulnerability

**Please do not open a public issue for a security problem.** Report it privately on GitHub:

1. Open [Report a vulnerability](https://github.com/LUKICSLA/Purgia/security/advisories/new)
   (or the repository's **Security and quality** tab › **Report a vulnerability**). You need a GitHub account.
2. Describe the problem. These details help the most:
   - the Purgia version and channel (stable or nightly)
   - how it was installed (`.msi`, `Setup.exe` or portable zip) and whether it ran as administrator
   - your Windows version
   - steps to reproduce it and what an attacker could gain

Only you and the maintainer can see the report. Please keep the details private until a fixed version is released.
There is no guaranteed response time.

Before you attach logs from `%LocalAppData%\PurgiaData\logs`, remove anything private: they contain the names and paths of deleted files.

## What counts as a security problem

For example:

- another program or user gaining administrator rights through Purgia, its scheduled tasks or its installer
- Purgia deleting, overwriting or moving files outside the chosen target, for example through a junction or symlink
- Purgia deleting files in a protected or excluded folder
- a way to make Purgia install a fake or modified update
- a crafted file, disk or drive image that runs code when Purgia reads it
- Purgia sending data that the [README](README.md) does not mention

Please use a normal [issue](https://github.com/LUKICSLA/Purgia/issues) for other bugs, antivirus false positives and the
Windows SmartScreen warning. The warning is a known limitation: Purgia is not code-signed yet.
Every release lists SHA-256 checksums you can compare with your download.
