# Contributing to Purgia

Thank you for helping. Bug reports, ideas and pull requests are all welcome.
Everyone taking part is expected to follow the [Code of Conduct](CODE_OF_CONDUCT.md).

## Bugs, ideas and questions

- **Bug or idea:** open an [issue](https://github.com/LUKICSLA/Purgia/issues/new/choose) and pick a form.
- **Question:** ask in [Discussions](https://github.com/LUKICSLA/Purgia/discussions).
- **Security problem:** do not open an issue, follow the [security policy](SECURITY.md).

For a bigger change, please open an issue first, so that nobody works on something that does not fit the project.

## Building

You need Windows 10 or 11 and the [.NET SDK](https://dotnet.microsoft.com/download) 10.0.

```powershell
dotnet build Purgia.sln -c Release
dotnet run --project src\Purgia.Wpf
```

`.\tools\run-clean.ps1` starts Purgia as a new user and leaves your own settings untouched.
**Cleaning and the other tools still work for real**, so try changes that delete something on test files.

The wiki describes the [folders](https://github.com/LUKICSLA/Purgia/wiki/Architecture) and [how to add](https://github.com/LUKICSLA/Purgia/wiki/Extending-Purgia) a cleanup category or a recovery format.

## Testing

Before you open a pull request, run the build, the core tests and the self-test of the app:

```powershell
.\tools\check.ps1          # everything
.\tools\check.ps1 -Core    # only the core tests (fast)
```

- New logic in `src/Purgia.Core` should come with a check in `tests/Purgia.Core.SmokeTests`: every area has its own file, `TestKit` holds the shared helpers and `Program.cs` the list of groups that run.
- The file recovery test needs Linux and root: `sudo tests/Purgia.Recovery.NtfsTest/run-ntfs-test.sh`.
  The [wiki](https://github.com/LUKICSLA/Purgia/wiki/Testing#recovery-test) lists the tools it uses.
- GitHub runs all of these on every pull request, together with a test of installing and updating Purgia.

## Rules for changes

- **Deleting must stay safe.** Never follow junctions or symlinks, respect exclusions and protected folders, and show what will be
  deleted before it happens. The wiki lists all the [safety rules](https://github.com/LUKICSLA/Purgia/wiki/Safety-and-Your-Data#what-purgia-wont-do).
- **Nothing is sent anywhere.** Do not add telemetry or new network requests.
- **No new NuGet packages.** Velopack is the only one.
- Keep logic in `Purgia.Core` and the interface in `Purgia.Wpf`. Texts in the app and comments in the code are in English.
- Check changes to the interface in both the light and the dark theme.
- When a feature changes, update the built-in guide (`src/Purgia.Wpf/Help/HelpContent.*.cs`, one file per group of topics) and the README too.

## Pull requests

Keep a pull request to one change and say what it does and how you tested it.
Do not change `<Version>` or add tags, the maintainer publishes releases.

Purgia is licensed under the [GNU GPL v3.0](LICENSE), and your contribution will be published under the same license.
