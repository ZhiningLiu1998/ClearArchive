# Core test fixtures

`sample.*`, `single.txt.*`, `named.gz`, `encrypted*.7z`, `aes.zip`, and
`zipcrypto.zip`, `blocks-*.txt.xz`, and `empty.txt.xz` contain original test text.
Regenerate them with Python 3, 7-Zip, and `xz` by running `python3 generate.py`
in this directory. Their test-only
password is `fixture-pass`. `encrypted-headers.7z` encrypts the file names too.

The eight `rar*.rar` files are decoded, unmodified fixtures from libarchive
commit `cce8852a3645662e5a56400c5b474c339866643d`. Exact upstream paths are in
`libarchive-sources.json`; copyright notices and redistribution terms are in
`LICENSE.libarchive.txt`. The original files use uuencoding and can be
downloaded from the repository and decoded with Python's `binascii.a2b_uu`.
The encrypted RAR test password is `12345678`.

The RAR fixtures cover RAR4 regular files, RAR4 data/header encryption, RAR5
stored and compressed data, a RAR5 solid archive, symbolic links and hard links.
The tests compare extracted contents, including the generated integer data
in libarchive's RAR5 compression fixtures.

These fixtures establish the tested variants. They do not imply support for
every compression method, split volume, encryption scheme, or damaged archive.
GZip and XZ support one compressed stream; concatenated streams are outside the
supported variants.
The three-block XZ samples cover no check, CRC32, CRC64, and SHA-256.
