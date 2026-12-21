"""Verify the Windows OpenXR editor payload before making its download ZIP."""

import hashlib
from pathlib import Path
import sys
import zipfile


DATA = "ImmUnityEditor_Data"
PLUGINS = f"{DATA}/Plugins/x86_64"
ENCODER = f"{DATA}/StreamingAssets/ffmpeg"
PROJECT = Path("code/ImmUnitySampleProject")
REQUIRED = (
    "ImmUnityEditor.exe", "UnityPlayer.dll", f"{DATA}/globalgamemanagers",
    f"{ENCODER}/licenses/ffmpeg_COPYING", f"{ENCODER}/licenses/x264_COPYING",
    f"{ENCODER}/licenses/x265_COPYING", f"{ENCODER}/licenses/zlib_LICENSE",
)


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").digest()


def package(root):
    for name in REQUIRED:
        path = root / name
        if not path.is_file() or not path.stat().st_size:
            raise ValueError(f"Missing Windows editor file {name}")
    # Unity can place AnyCPU loader libraries directly under Plugins.
    for dll in ("UnityOpenXR.dll", "openxr_loader.dll"):
        if not any((root / directory / dll).is_file() and (root / directory / dll).stat().st_size
                   for directory in (PLUGINS, f"{DATA}/Plugins")):
            raise ValueError(f"Missing OpenXR library {dll}")
    for name, source in (
        (f"{ENCODER}/bin/ffmpeg.exe", "Support/ThirdParty/ffmpeg/bin/ffmpeg.exe"),
        (f"{PLUGINS}/ImmUnityPlugin.dll", "Packages/com.immersive-foundation.imm-unity/Plugins/x86_64/ImmUnityPlugin.dll"),
        (f"{PLUGINS}/ImmStrokeReader.dll", "Packages/com.immersive-foundation.imm-stroke-reader/Plugins/x86_64/ImmStrokeReader.dll"),
    ):
        if digest(root / name) != digest(PROJECT / source):
            raise ValueError(f"Unexpected Windows editor binary {name}")

    archive = root.parent / "ImmUnityEditor-Windows.zip"
    with zipfile.ZipFile(archive, "w", zipfile.ZIP_DEFLATED, compresslevel=5) as output:
        for path in sorted(root.rglob("*")):
            relative = path.relative_to(root)
            if not path.is_file() or "DoNotShip" in relative.parts[0] or path.suffix.lower() == ".pdb":
                continue
            output.write(path, relative.as_posix())
    print(f"Packaged {archive} ({archive.stat().st_size:,} bytes)")


if __name__ == "__main__":
    package(Path(sys.argv[1]))
