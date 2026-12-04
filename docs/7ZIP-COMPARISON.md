# NoZip compared with 7-Zip

NoZip opens an archive, lets you browse it, extracts all of it or only what you select, and tests
it. It also makes new ZIP and TAR.GZ archives, but does not change existing ones. The table shows
where it differs from 7-Zip, so you can tell whether it covers what you use.

## What each can do today

| Task | NoZip | 7-Zip 26.06 |
| --- | --- | --- |
| Open and extract ZIP, 7z, RAR4 and RAR5, TAR (also `.tar.gz`, `.tar.bz2`, `.tar.xz`), and a single GZip, BZip2 or XZ file | Yes | Yes |
| Open encrypted archives | Yes: ZIP (ZipCrypto and AES-256), 7z (AES, also with encrypted file names), RAR4 (also with encrypted file names). Encrypted RAR5 has not been tested yet. | Yes |
| Create encrypted archives | No | AES-256 in 7z and ZIP |
| Create archives | ZIP (deflated or stored) and TAR.GZ, from files and folders, with four compression levels. Files in an existing archive cannot be added, updated or deleted. | 7z, ZIP, TAR, GZip, BZip2, XZ and WIM; not RAR |
| Split archives (`name.7z.001`, `name.7z.002`, …) | No | Yes |
| Test an archive without extracting it | Yes, with **Test**: it reads every file and checks its size and checksum where the archive stores them, without writing anything. Extraction makes the same checks and stops with an error on a mismatch. | Yes, with the Test command |
| Other formats, such as CAB, ISO and WIM | No | Yes |
| Explorer right-click menu | No | Yes |
| Command line | Opens one archive in the window: `NoZip.exe path\to\archive.zip`. No other commands. | Full command-line version |

NoZip never runs or opens files from an archive, and it lists symbolic and hard links but does not
create them; extraction skips them and reports how many it skipped. These are deliberate safety
choices, not gaps.

## Suggested order for closing the gaps

These are suggestions, not plans.

1. **Read split archives.** Large downloads often come in parts, so this matters most for an
   extractor.
2. **Create 7z archives and encrypted archives (AES-256 in ZIP and 7z).** Together with changing
   existing archives, this would turn NoZip into a full archive manager, so decide on that scope first.
3. **Smaller additions:**
   - other formats such as CAB, ISO and WIM, when users ask for them and test archives exist;
   - an Explorer menu and command-line extraction;
   - per-file overwrite choices and automatic renaming (today it is skip or overwrite for the whole
     extraction);
   - extracting several archives at once.

## Sources

Checked on 2026-12-02 against 7-Zip 26.06 (2026-11-06):
- [7-Zip home page](https://www.7-zip.org/):
  - formats it packs and unpacks (7z, XZ, BZIP2, GZIP, TAR, ZIP, WIM) and unpacks only (including
    CAB, ISO and RAR);
  - AES-256 encryption in 7z and ZIP;
  - Windows Shell integration and the command-line version.
- [7-Zip: How to recover corrupted 7z archive](https://www.7-zip.org/recover.html): the Test command,
  and multi-volume archives such as `a.7z.001`.

NoZip's column comes from its source (`src/NoZip.Core/IArchiveService.cs`,
`src/NoZip.Core/ArchiveService.cs`, `src/NoZip.Core/ArchiveCreation.cs`,
`src/NoZip.Core/ArchiveVerification.cs`, `src/NoZip.App/App.axaml.cs`) and from the test archives
in `tests/NoZip.Core.Tests/Fixtures`.
