#!/usr/bin/env python3
"""Replace one native library in an APK before zip-aligning and signing it."""

from __future__ import annotations

import argparse
import shutil
import struct
import tempfile
import zipfile
from pathlib import Path, PurePosixPath


SIGNATURE_SUFFIXES = (".SF", ".RSA", ".DSA", ".EC")


def is_signature_entry(name: str) -> bool:
    path = PurePosixPath(name)
    return (
        len(path.parts) == 2
        and path.parts[0].upper() == "META-INF"
        and path.name.upper().endswith(SIGNATURE_SUFFIXES)
    )


def set_version_code(manifest: bytes, version: int) -> bytes:
    """Update the root android:versionCode integer in Unity's compiled binary XML."""
    if not 1 <= version <= 2_100_000_000:
        raise ValueError("Invalid Android version code")
    kind, offset, total = struct.unpack_from("<HHI", manifest)
    if kind != 3 or offset < 8 or total != len(manifest):
        raise ValueError("Expected compiled AndroidManifest.xml")
    resources = ()
    while offset < total:
        kind, header, size = struct.unpack_from("<HHI", manifest, offset)
        if not 8 <= header <= size <= total - offset:
            raise ValueError("Malformed Android XML chunk")
        start, end = offset + header, offset + size
        if kind == 0x0180:  # RES_XML_RESOURCE_MAP_TYPE
            resources = struct.unpack(f"<{(size - header) // 4}I", manifest[start:end])
        elif kind == 0x0102:  # First start element is the manifest.
            first, stride, count = struct.unpack_from("<HHH", manifest, start + 8)
            if first < 20 or stride < 20 or start + first + count * stride > end:
                raise ValueError("Malformed Android manifest attributes")
            for i in range(count):
                attr = start + first + i * stride
                name = struct.unpack_from("<I", manifest, attr + 4)[0]
                if name < len(resources) and resources[name] == 0x0101021B:
                    if manifest[attr + 15] not in (0x10, 0x11):
                        raise ValueError("Expected integer android:versionCode")
                    result = bytearray(manifest)
                    struct.pack_into("<I", result, attr + 8, 0xFFFFFFFF)  # No stale raw string.
                    struct.pack_into("<I", result, attr + 16, version)
                    return bytes(result)
            break
        offset = end
    raise ValueError("No android:versionCode on the manifest")


def repack(input_apk: Path, library: Path, entry: str, output_apk: Path, version_code: int | None = None) -> None:
    if not input_apk.is_file():
        raise FileNotFoundError(f"input APK not found: {input_apk}")
    if not library.is_file():
        raise FileNotFoundError(f"native library not found: {library}")

    normalized_entry = PurePosixPath(entry).as_posix().lstrip("/")
    output_apk.parent.mkdir(parents=True, exist_ok=True)

    with tempfile.TemporaryDirectory(dir=output_apk.parent) as temp_dir:
        temporary_output = Path(temp_dir) / output_apk.name
        replaced = False
        with zipfile.ZipFile(input_apk, "r") as source, zipfile.ZipFile(
            temporary_output, "w", allowZip64=True
        ) as destination:
            for info in source.infolist():
                if info.filename == normalized_entry:
                    replacement = zipfile.ZipInfo(info.filename, info.date_time)
                    replacement.compress_type = zipfile.ZIP_STORED
                    replacement.comment = info.comment
                    replacement.extra = info.extra
                    replacement.create_system = info.create_system
                    replacement.external_attr = info.external_attr
                    replacement.flag_bits = info.flag_bits & ~0x08
                    destination.writestr(replacement, library.read_bytes())
                    replaced = True
                elif version_code is not None and info.filename == "AndroidManifest.xml":
                    destination.writestr(info, set_version_code(source.read(info), version_code))
                elif not is_signature_entry(info.filename):
                    destination.writestr(info, source.read(info.filename))

        if not replaced:
            raise ValueError(f"APK does not contain native library entry: {normalized_entry}")
        shutil.move(temporary_output, output_apk)


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--input-apk", required=True, type=Path)
    parser.add_argument("--library", required=True, type=Path)
    parser.add_argument("--entry", required=True)
    parser.add_argument("--output-apk", required=True, type=Path)
    parser.add_argument("--version-code", type=int)
    args = parser.parse_args()

    repack(args.input_apk, args.library, args.entry, args.output_apk, args.version_code)
    print(f"Repacked {args.entry} into {args.output_apk}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
