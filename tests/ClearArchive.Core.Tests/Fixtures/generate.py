"""Regenerate original fixtures with Python 3, 7z, and xz."""

import bz2
import gzip
import io
import lzma
import os
from pathlib import Path
import subprocess
import tarfile
import tempfile
import zipfile


ROOT = Path(__file__).resolve().parent
FILES = {
    "root.txt": b"ClearArchive fixture\n",
    "folder/one.txt": b"First file\n",
    "folder/\u4e8c.txt": b"Second file, Unicode\n",
}
DATE = (2024, 1, 2, 3, 4, 6)
EPOCH = 1704164646


def write_xz_check_fixtures():
    payload = FILES["root.txt"] * 8192
    for check in ("none", "crc32", "crc64", "sha256"):
        encoded = subprocess.run(
            ["xz", "--format=xz", f"--check={check}", "--block-size=65536", "--threads=1", "-c"],
            input=payload,
            capture_output=True,
            check=True,
        ).stdout
        (ROOT / f"blocks-{check}.txt.xz").write_bytes(encoded)
    (ROOT / "empty.txt.xz").write_bytes(lzma.compress(b""))


def main():
    with zipfile.ZipFile(ROOT / "sample.zip", "w", zipfile.ZIP_DEFLATED) as archive:
        for name, data in FILES.items():
            entry = zipfile.ZipInfo(name, DATE)
            entry.compress_type = zipfile.ZIP_DEFLATED
            entry.external_attr = 0o100644 << 16
            archive.writestr(entry, data)
        archive.writestr(zipfile.ZipInfo("empty/", DATE), b"")

    buffer = io.BytesIO()
    with tarfile.open(fileobj=buffer, mode="w", format=tarfile.USTAR_FORMAT) as archive:
        for name, data in FILES.items():
            entry = tarfile.TarInfo(name)
            entry.size = len(data)
            entry.mtime = EPOCH
            entry.mode = 0o644
            archive.addfile(entry, io.BytesIO(data))
        entry = tarfile.TarInfo("empty/")
        entry.type = tarfile.DIRTYPE
        entry.mode = 0o755
        entry.mtime = EPOCH
        archive.addfile(entry)
    tar_data = buffer.getvalue()
    (ROOT / "sample.tar").write_bytes(tar_data)
    for suffix, compress in (
        ("gz", lambda data: gzip.compress(data, mtime=EPOCH)),
        ("bz2", bz2.compress),
        ("xz", lzma.compress),
    ):
        (ROOT / f"sample.tar.{suffix}").write_bytes(compress(tar_data))
        (ROOT / f"single.txt.{suffix}").write_bytes(compress(FILES["root.txt"]))
    with (ROOT / "named.gz").open("wb") as target:
        with gzip.GzipFile(filename="original.txt", fileobj=target, mode="wb", mtime=EPOCH) as archive:
            archive.write(FILES["root.txt"])
    write_xz_check_fixtures()

    with tempfile.TemporaryDirectory(prefix="cleararchive-fixtures-", dir=ROOT) as directory:
        source = Path(directory)
        for name, data in FILES.items():
            target = source / name
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_bytes(data)
            os.utime(target, (EPOCH, EPOCH))
        (source / "empty").mkdir()
        for target in (source / "empty", source / "folder", source):
            os.utime(target, (EPOCH, EPOCH))
        for name, options in (
            ("sample.7z", ["-t7z", "-m0=lzma2"]),
            ("encrypted.7z", ["-t7z", "-m0=lzma2", "-pfixture-pass", "-mhe=off"]),
            ("encrypted-headers.7z", ["-t7z", "-m0=lzma2", "-pfixture-pass", "-mhe=on"]),
            ("zipcrypto.zip", ["-tzip", "-mem=ZipCrypto", "-pfixture-pass"]),
            ("aes.zip", ["-tzip", "-mem=AES256", "-pfixture-pass"]),
        ):
            target = ROOT / name
            target.unlink(missing_ok=True)
            subprocess.run(
                ["7z", "a", "-bd", "-y", *options, str(target), "root.txt", "folder", "empty"],
                cwd=source,
                check=True,
                stdout=subprocess.DEVNULL,
            )


if __name__ == "__main__":
    main()
