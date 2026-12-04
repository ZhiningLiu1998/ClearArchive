# NoZip

NoZip is a small archive tool for Windows 10 and 11 (x64). Open an archive, look through its
folders, extract everything or only the files you select, test it, or make a new ZIP or TAR.GZ
archive.

## Features

- Open an archive with **Open…** (Ctrl+O), by dropping it on the window, or from the command line:
  `NoZip.exe path\to\archive.zip`. Dropping one file opens it; dropping a folder or several items
  starts a new archive with them.
- Browse folders with the breadcrumb bar, **Up**, Enter and Backspace. Double-clicking a file does
  nothing: NoZip never runs or opens files from an archive.
- Search names in the current folder and its subfolders. Sort by name, size, packed size or
  modification date.
- Extract all files, or only the selected files and folders. The destination defaults to a folder
  named after the archive, next to it; a single compressed file goes next to the archive.
- Existing files are skipped unless **Overwrite existing files** is checked.
- Encrypted archives ask for the password in the window, and a wrong password can be retried. The
  password is kept in memory only while that archive is open; it is never saved or logged.
- Extraction shows progress and can be canceled. Files finished before canceling are kept; the
  unfinished file is removed.
- After extracting, **Open folder** shows the destination in File Explorer.
- **Test** (Ctrl+T) reads every file of the open archive and checks its size and checksum where the
  archive stores them, without writing anything. Encrypted archives ask for the password. In windows
  narrower than 640 pixels the button is hidden; Ctrl+T and **Test archive** in the list's right-click
  menu still work.
- **New archive…** (Ctrl+N) makes a ZIP or TAR.GZ archive. Add files and folders with **Add files…**
  and **Add folder…** or by dropping them on the window; they become the top level of the archive, and
  Delete removes the selected ones. **Save as** suggests a name and folder next to the first item that
  are not taken yet. **Advanced** chooses the format and the compression (No compression, Fastest,
  Balanced or Smallest); typing `.zip`, `.tar.gz` or `.tgz` at the end of the name chooses the format
  as well. An existing file is replaced only after you confirm, and only once the new archive is
  complete. Items that are or contain symbolic links or junctions are refused. Creating shows progress
  and can be canceled, which leaves no partial file; the new archive then opens in the window.
  Esc or the close button next to **New archive** returns to the archive that was open.
- Updates in **Settings** > **Updates**, which shows the version. NoZip never checks by itself: **Check
  for updates** looks for a newer release on GitHub, and **Download** fetches it in the background, then
  verifies its size and SHA-256 checksum. Nothing changes until you choose **Restart to update**, which
  waits while an archive is being opened, extracted, created or tested: NoZip closes, a separate helper
  replaces the program files in its folder and starts it again, and **Updates** shows the result. The
  folder must be writable.
- Light and dark themes follow Windows.
- On Windows 11 with a hardware graphics adapter, the top rows and footer can show a blurred view of
  the windows behind; the file list stays solid. In **Settings** (the gear at the right of the
  toolbar), **Glass** is Frosted (the default) or Liquid, where the toolbar and footer float as rounded
  panes over the list's solid colour, and **Strength** runs from Off (0) to 100, the default. The
  choices are remembered; an earlier choice to turn it off, or a saved strength, is kept. On Windows
  10, with only a software adapter (such as the Microsoft Basic Render Driver), or when the adapter
  cannot be read, the window stays solid; high contrast, transparency effects turned off, energy
  saver and remote sessions also keep it solid. Strength is then disabled and Settings says why; the
  style can still be chosen. So far only the solid fallback has been checked, on a Windows virtual
  machine; the glass and its performance on real hardware are not verified yet.
- **Settings** > **Advanced** > **Icon** picks the app icon: Simple (the default), Dot or Pixel. The
  window, the taskbar button and the name row at the top change at once, and the choice is
  remembered; the rest of the window looks the same. `NoZip.exe`, its shortcuts and File Explorer
  keep the Simple icon.
- No telemetry, no account.

## Supported formats

These formats are covered by the test archives in this repository:

| Format | Tested variants |
| --- | --- |
| ZIP | Stored and deflated files; ZipCrypto and AES-256 encryption |
| 7z | LZMA2; AES encryption, including encrypted file names |
| RAR | RAR4 and RAR5, including solid archives; RAR4 encryption, including encrypted file names |
| TAR | USTAR, PAX and GNU; `.tar.gz`, `.tar.bz2` and `.tar.xz` |
| GZip, BZip2, XZ | A single compressed file; GZip with one member, XZ with one stream |

New archives are ZIP (deflated or stored files) or TAR.GZ (PAX headers); NoZip does not encrypt or
split them, and does not change existing archives.

Not supported: split (multi-volume) archives and concatenated GZip or XZ streams. Other compression
methods and encryption variants have not been tested. Symbolic and hard links are listed but never
created: extraction skips them and reports how many were skipped.

The main differences from 7-Zip are listed in [docs/7ZIP-COMPARISON.md](docs/7ZIP-COMPARISON.md).

## Keyboard

| Key | Action |
| --- | --- |
| Ctrl+O | Open an archive |
| Ctrl+N | New archive |
| Ctrl+T | Test the open archive |
| Ctrl+F | Search |
| Enter, double-click | Open the selected folder |
| Backspace, Alt+Up | Up one folder |
| Ctrl+A | Select all entries in the list |
| Delete | Remove the selected items from a new archive |
| Enter in **Save as** | Create the new archive |
| Esc | Clear the search, close the password or replace prompt, or close a new archive |
| Alt+underlined letter | Use that button, for example Alt+A for **Extract all** |

## Download and run

Download `NoZip-<version>-win-x64.zip` from the
[Releases](https://github.com/ZhiningLiu1998/NoZip/releases) page, extract it to any folder and run
`NoZip.exe`. The package includes the .NET runtime and needs no installation or administrator rights.
It is not code-signed, so Windows SmartScreen may warn the first time it runs. Later versions can
be installed from **Settings** > **Updates**.

Upgrading from LarryZip or ClearArchive: while `%LOCALAPPDATA%\NoZip\settings.json` does not exist,
NoZip reads its settings from `%LOCALAPPDATA%\LarryZip\settings.json`, or, when that does not exist
either, from `%LOCALAPPDATA%\ClearArchive\settings.json`. It never changes or deletes the old files;
the first change is saved to the NoZip file together with the settings read from the old one.

## Build from source

All builds and checks run locally; there is no CI workflow. Install the .NET SDK version in
`global.json` and PowerShell 7, then from the repository root:

```powershell
pwsh -File scripts/test.ps1
pwsh -File scripts/publish-windows.ps1
pwsh -File scripts/smoke-windows.ps1 -PackagePath artifacts/packages/NoZip-<version>-win-x64.zip
```

1. `scripts/test.ps1` builds the solution and runs the core tests (opening, extracting, creating and
   testing the fixture archives, and the update service) and the UI tests, which drive the main window
   and the Updates window with a simulated archive and update service.
2. `scripts/publish-windows.ps1` writes the portable package, with its update manifest, to
   `artifacts/packages/NoZip-<version>-win-x64.zip`, with the version from `Directory.Build.props`.
3. `scripts/smoke-windows.ps1` extracts the package and runs `NoZip.exe` on the Windows desktop. It
   moves the pointer and brings the window to the front, so run it in a virtual machine or on a desktop
   that is not in use.

To run the app during development, use `dotnet run --project src/NoZip.App`.

UI changes follow the shared No design standard in [docs/DESIGN.md](docs/DESIGN.md).

## License

NoZip is licensed under the GNU General Public License v3.0 or later; see `LICENSE`.
Third-party components and their licenses are listed in `THIRD_PARTY_NOTICES.md`.
