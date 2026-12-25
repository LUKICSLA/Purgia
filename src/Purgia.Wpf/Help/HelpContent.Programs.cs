namespace Purgia.Wpf.Help;

internal static partial class HelpContent
{
    private static HelpTopic[] ProgramsTopics =>
    [
        new("apps", "Applications", "\uE71D", """
# Applications

Installed programs with their size, date and publisher – and a complete uninstall that also removes what the program's own uninstaller leaves behind.

## Complete uninstall

1. Select one or more programs. **Silent where possible** uses the quiet uninstall (or MSI) mode; **Create a restore point first** is recommended.
2. Click **Uninstall**. The program's own uninstaller runs; Purgia waits for it, also when it restarts itself from Temp.
3. Purgia then looks for **leftovers**: folders, shortcuts, registry keys, startup entries, services and scheduled tasks. Choose **Fast** or **Deep** scan – the deep scan also looks one folder level deeper, in Temp and Documents, and searches the whole registry for anything pointing to the program's folders.
4. Items that surely belong to the program are selected; items only named like it are offered unselected. **Remove selected**, or **Keep all**.

Files go to the Recycle Bin (or are overwritten with **Overwrite files securely**), registry entries are backed up first and can be restored under [Registry › Backups](topic:registry#backups).

> [!IMPORTANT]
> A folder that holds another installed program, a root folder or a protected folder is never offered for removal. Neither is a folder excluded in [Settings](topic:settings#exclusions), or one that contains it.

## Force removal

For programs whose uninstaller is missing or broken: Purgia removes the program's folders and entries directly, with the same leftover check.

## Install with tracking

**Install with tracking…** records program folders, shortcuts, registry, services and tasks before and after an installation. Everything the installer added can be removed later on the **Tracked installs** tab (**Remove everything it added**) – also for programs without an uninstall entry. Items that are not named like the program or its publisher are listed unselected, because another program may have added them at the same time. So are services whose file is in the Windows folder, such as drivers. If you leave something out, the record stays on the tab.

## Old leftovers

**Find old leftovers** looks for folders no installed program uses (program folders without programs, data folders unused for half a year), settings that point only to deleted folders and broken shortcuts of programs uninstalled long ago.

## Browser extensions

Extensions of Chrome, Edge, Brave, Vivaldi, Opera and Firefox with their state, store origin and whether they can access all websites. Extensions loaded from a folder (developer mode) are listed too, as **not from the store**. **Open in browser** opens the extension's page; Firefox add-ons can be removed directly.

> [!TIP]
> Turn on **Uninstall with Purgia** in Settings › Explorer to uninstall right from the context menu of a program or shortcut.
"""),

        new("updates", "Updates", "\uE895", """
# Updates

Finds outdated programs and updates them in bulk, silently.

1. Click **Check**. Purgia asks winget (the Windows Package Manager) which installed programs have a newer version.
2. Select the programs and click **Update selected**. Follow the progress in the live log below. **Cancel** waits for the program being updated and does not start the next one.

If the PowerShell module Microsoft.WinGet.Client is missing, **Install module** adds it (Purgia also works with winget's text output).

> [!NOTE]
> winget is part of Windows 10 (newer builds) and Windows 11 as *App Installer*. If it is missing, install App Installer from the Microsoft Store.

Updates of Purgia itself are in [Settings](topic:settings#purgia-updates).
"""),

        new("drivers", "Drivers", "\uE964", """
# Drivers

Newer drivers from trustworthy sources, and removal of old driver versions that take up gigabytes.

## Available updates (Windows Update)

Click **Check**. Purgia asks Windows Update for drivers signed by Microsoft and offered for exactly this hardware – no third-party driver databases. Select them and click **Install selected**; a restore point is created first (**Create a restore point first**), and Purgia asks for a restart when needed.

## From manufacturer

Graphics drivers often reach the manufacturer's website months earlier than Windows Update.

- **NVIDIA** cards are checked through NVIDIA's official driver lookup (no hardware details are sent). **Download and install** downloads the installer only from NVIDIA's server over https and starts it only with a valid NVIDIA signature.
- **AMD** and **Intel** have no public lookup – **Manufacturer's driver page** opens their official detection page.

## Old drivers

Windows keeps every driver version ever installed in the Driver Store – a graphics driver is often 1 GB or more. **Scan** lists:

- older versions of drivers that have a newer version installed (pre-selected),
- drivers of devices that are no longer connected (unchecked),
- drivers no device uses (unchecked).

**Remove selected** uses `pnputil` without force, so Windows itself refuses to remove a driver a connected device uses. **Back up first** exports the drivers, and a restore point is created. Drivers needed to start Windows are marked.

## Installed drivers

An overview with date and age; unsigned and very old drivers are marked.
"""),
    ];
}
