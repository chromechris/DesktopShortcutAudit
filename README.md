# Desktop Shortcut Audit

Find Windows apps that are missing a desktop shortcut and add the ones you want. The app checks your personal desktop and the Public desktop, so a shortcut shared by all users counts as present.

[Download the latest Windows build](https://github.com/chromechris/DesktopShortcutAudit/releases/latest)

## Run the app

1. Download the Windows ZIP from **Releases** and extract it.
2. Open `App\DesktopShortcutAudit.exe`. Keep the files in the App folder together.
3. Wait for the first scan, then filter by **Missing shortcut** or search for a name or publisher.
4. Click **Add to desktop** on one row, or check several rows and click **Add selected**.

The release targets 64-bit Windows and requires the [Microsoft .NET 10 Desktop Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/10). It runs as a standard user. No installer or account is required.

## Read the results

| Status | Meaning |
| --- | --- |
| On desktop | A matching shortcut exists on your desktop or the Public desktop. |
| Missing shortcut | The app has a usable launcher and no matching desktop shortcut. |
| No launcher found | The app is registered, but Windows didn't provide a suitable launcher. |

Select a row to inspect the source and any matching desktop paths. **Select missing** toggles every eligible row in the filtered list, including rows below the scroll area. **Add selected** applies to checked rows in the current view. **Clear selection** clears all checks, including hidden ones.

Use **Ctrl+F** to search, **Escape** to clear the search field, and **F5** to scan again. You can hide the details pane from the View menu.

## How it works

Desktop Shortcut Audit reads desktop app registrations and Start Menu launchers for the current user and the PC. It filters out known Windows components, runtimes, and maintenance tools. It checks matching shortcut targets and launch arguments, so renamed shortcuts can still be recognized.

Version 1.3 queries packaged app identities directly from the Windows Apps folder while Windows PowerShell checks which Microsoft Store packages are removable for the current user. It keeps localized display names and checks each launch identity against the eligible package families. If direct enumeration fails, it tries `Get-StartApps`. Each scan reads current data. If a Store query fails or times out, **View scan notes** explains what happened and the rest of the inventory stays available.

The app copies existing Start Menu shortcuts, including their icons, arguments, and working directories. It supports game protocol shortcuts such as Steam `.url` files. For Store apps it creates a shortcut using the Windows app identity.

New shortcuts go to your personal desktop. If a filename is in use, the app chooses a numbered name. Before each copy it checks for duplicates on both desktops. During one batch, it reuses previously read shortcuts with the same path, size, and creation and modification times. Press **F5** for a fresh check if another program edits a shortcut while preserving those properties.

## Scope and privacy

Windows does not always distinguish apps you installed from removable built-in or manufacturer-supplied apps. Some bundled utilities can appear. Portable apps with no Start Menu entry or installed-app registration may be missed. Desktop subfolders are excluded. The app does not guess launch commands from uninstall records.

The app processes the inventory locally. It never uploads scan results or launches the apps it audits. The optional JSON export contains app names, paths, and command arguments. Keep it private.

## Build and test

Use a Windows machine with the .NET 10 SDK or a newer SDK with the .NET 10 targeting packs. The project uses C# and WPF with no third-party packages.

```powershell
dotnet publish .\Source\DesktopShortcutAudit.csproj -c Release --no-self-contained -o .\App
dotnet .\App\DesktopShortcutAudit.dll --self-test .\test-results.txt
Get-Content .\test-results.txt
```

The tests create shortcuts in a temporary folder and remove the test folder on completion. They never write to the real desktop. To export a local inventory, run the following command.

```powershell
dotnet .\App\DesktopShortcutAudit.dll --audit-json .\audit.json
```
