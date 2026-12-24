## What does this change?

<!-- What it does and why. Link the issue if there is one: Fixes #123 -->

## How did you test it?

<!-- Windows version, what you tried, a screenshot for changes to the interface -->

## Checklist

- [ ] `.\tools\check.ps1` passes
- [ ] New logic in `Purgia.Core` has a check in the smoke tests
- [ ] Anything that deletes files respects exclusions and protected folders and does not follow links
- [ ] No new network requests or NuGet packages
- [ ] The built-in guide and the README are updated, if a feature changed

<!-- Leave a box empty if it does not apply and say why. Security problem? Do not describe it here, see SECURITY.md. -->
