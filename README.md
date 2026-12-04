# NoZip

NoZip is a small archive browser and extractor for Windows 10 and 11 (x64). Open an archive,
look through its folders, and extract everything or only the files you select.

## Features

- Open an archive with **Open…** (Ctrl+O), by dropping it on the window, or from the command line:
  `NoZip.exe path\to\archive.zip`.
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
- Light and dark themes follow Windows.
- On Windows 11 with a hardware graphics adapter, the top rows and footer can show a frosted-glass
  view of the windows behind; the file list stays solid. **Frosted glass** in **Settings** (the gear
  at the right of the toolbar) turns it off, and the choice is remembered. On Windows 10, with only a
  software adapter (such as the Microsoft Basic Render Driver), or when the adapter cannot be read, the
  window stays solid and the switch is hidden; the saved choice is kept. High contrast,
  transparency effects turned off, energy saver and remote sessions also keep it off. So far only
  the solid fallback has been checked, on a Windows virtual machine; the frosted effect and its
  performance on real hardware are not verified yet.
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

Not supported: split (multi-volume) archives and concatenated GZip or XZ streams. Other compression
methods and encryption variants have not been tested. Symbolic and hard links are listed but never
created: extraction skips them and reports how many were skipped.

The main differences from 7-Zip are listed in [docs/7ZIP-COMPARISON.md](docs/7ZIP-COMPARISON.md).

## Keyboard

| Key | Action |
| --- | --- |
| Ctrl+O | Open an archive |
| Ctrl+F | Search |
| Enter, double-click | Open the selected folder |
| Backspace, Alt+Up | Up one folder |
| Ctrl+A | Select all entries in the list |
| Esc | Clear the search, or close the password prompt |
| Alt+underlined letter | Use that button, for example Alt+A for **Extract all** |

## Download and run

The latest release is v0.1.2 on the [Releases](https://github.com/ZhiningLiu1998/NoZip/releases)
page. It was published before the rename: download `ClearArchive-0.1.2-win-x64.zip`, extract it to any
folder and run `ClearArchive.exe`. The package includes the .NET runtime and needs no installation or
administrator rights. It is not code-signed, so Windows SmartScreen may warn the first time it runs.

Packages with the new name, from version 0.2.0, are built by the manually started Windows workflow
(see [Build from source](#build-from-source)) and kept as workflow artifacts for 3 days; none has been
released yet.

Upgrading from LarryZip or ClearArchive: while `%LOCALAPPDATA%\NoZip\settings.json` does not exist,
NoZip reads its settings from `%LOCALAPPDATA%\LarryZip\settings.json`, or, when that does not exist
either, from `%LOCALAPPDATA%\ClearArchive\settings.json`. It never changes or deletes the old files;
the first change is saved to the NoZip file together with the settings read from the old one.

## Build from source

Build and test locally first. Install the .NET SDK version in `global.json` and PowerShell 7, then
from the repository root:

```powershell
pwsh -File scripts/test.ps1
pwsh -File scripts/publish-windows.ps1
```

The package is written to `artifacts/packages/NoZip-0.2.0-win-x64.zip`. To run the app
during development, use `dotnet run --project src/NoZip.App`.

The **Windows build and test** workflow runs only when started manually, on a standard
`windows-2025` runner, and keeps its artifacts for 3 days; it is meant for release candidates.
To repeat only the packaged-app checks, start it with `package_run_id` set to an earlier run that
has completed and uploaded the `NoZip-win-x64-portable` package. That run's own checks
need not have passed.

UI changes follow the shared No design standard in [docs/DESIGN.md](docs/DESIGN.md).

## License

NoZip is licensed under the GNU General Public License v3.0 or later; see `LICENSE`.
Third-party components and their licenses are listed in `THIRD_PARTY_NOTICES.md`.
