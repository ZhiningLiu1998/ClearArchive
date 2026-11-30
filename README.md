# ClearArchive

ClearArchive is a small archive browser and extractor for Windows 10 and 11 (x64). Open an archive,
look through its folders, and extract everything or only the files you select.

## Features

- Open an archive with **Open…** (Ctrl+O), by dropping it on the window, or from the command line:
  `ClearArchive.exe path\to\archive.zip`.
- Browse folders with the breadcrumb bar, **Up**, Enter and Backspace. Double-clicking a file does
  nothing: ClearArchive never runs or opens files from an archive.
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
- Light and dark themes follow Windows. No telemetry, no account.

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

Download `ClearArchive-<version>-win-x64.zip` from the
[Releases](https://github.com/ZhiningLiu1998/ClearArchive/releases) page, extract it to any folder and
run `ClearArchive.exe`. The package includes the .NET runtime and needs no installation or
administrator rights. It is not code-signed, so Windows SmartScreen may warn the first time it runs.

## Build from source

Install the .NET SDK version in `global.json` and PowerShell 7. From the repository root:

```powershell
pwsh -File scripts/test.ps1
pwsh -File scripts/publish-windows.ps1
```

The package is written to `artifacts/packages/ClearArchive-0.1.0-win-x64.zip`. To run the app
during development, use `dotnet run --project src/ClearArchive.App`.

## License

ClearArchive is licensed under the GNU General Public License v3.0 or later; see `LICENSE`.
Third-party components and their licenses are listed in `THIRD_PARTY_NOTICES.md`.
