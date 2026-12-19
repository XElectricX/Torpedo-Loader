#!/usr/bin/env python3
"""
Extracts managed assemblies and config files from Torpedia.exe's .NET single-file bundle
into a local reference directory (default: ./extracted) without modifying Torpedia.exe.
"""

import argparse
import os
import struct
import sys
import zlib
from pathlib import Path

# Standard .NET Core single-file bundle SHA-256 marker for ".net core bundle"
BUNDLE_SIGNATURE = bytes([
    0x8B, 0x12, 0x02, 0xB9, 0x6A, 0x61, 0x20, 0x38,
    0x72, 0x7B, 0x93, 0x02, 0x14, 0xD7, 0xA0, 0x32,
    0x13, 0xF5, 0xB9, 0xE6, 0xEF, 0xAE, 0x33, 0x18,
    0xEE, 0x3B, 0x2D, 0xCE, 0x24, 0xB3, 0x6A, 0xAE,
])


def read_7bit_str(buf: bytes, pos: int) -> tuple[str, int]:
    length = 0
    shift = 0
    while True:
        b = buf[pos]
        pos += 1
        length |= (b & 0x7F) << shift
        if (b & 0x80) == 0:
            break
        shift += 7
    s = buf[pos : pos + length].decode("utf-8")
    return s, pos + length


LAUNCHER_SIGNATURE = b"TORPEDO_LOADER_LAUNCHER_SIGNATURE_V1"


def extract_bundle(exe_path: Path, out_dir: Path) -> None:
    data = exe_path.read_bytes()
    if LAUNCHER_SIGNATURE in data:
        orig_exe = exe_path.with_name("Torpedia.orig.exe")
        if orig_exe.exists():
            print(
                f"Detected Torpedo Loader shim at {exe_path}; "
                f"using original game binary {orig_exe} instead."
            )
            exe_path = orig_exe
            data = exe_path.read_bytes()
        else:
            raise RuntimeError(
                f"{exe_path} is the Torpedo Loader launcher shim, and Torpedia.orig.exe was not found next to it."
            )

    sig_pos = data.find(BUNDLE_SIGNATURE)
    if sig_pos < 8:
        raise RuntimeError(f".NET single-file bundle signature not found in {exe_path}")

    (header_offset,) = struct.unpack_from("<q", data, sig_pos - 8)
    if header_offset <= 0 or header_offset >= len(data):
        raise RuntimeError(f"Invalid bundle header offset: {header_offset}")

    pos = header_offset
    major, minor, num_files = struct.unpack_from("<IIi", data, pos)
    pos += 12
    bundle_id, pos = read_7bit_str(data, pos)

    print(f"Found .NET Bundle v{major}.{minor} (id={bundle_id}, files={num_files}) in {exe_path}")

    if major >= 2:
        # depsJsonOffset, depsJsonSize, runtimeconfigOffset, runtimeconfigSize, flags
        pos += 40

    out_dir.mkdir(parents=True, exist_ok=True)
    out_root = out_dir.resolve()

    for i in range(num_files):
        if major >= 6:
            offset, size, comp_size, ftype = struct.unpack_from("<qqqB", data, pos)
            pos += 25
        else:
            offset, size, ftype = struct.unpack_from("<qqB", data, pos)
            comp_size = 0
            pos += 17

        rel_path, pos = read_7bit_str(data, pos)
        dest = (out_root / rel_path).resolve()
        if not str(dest).startswith(str(out_root)):
            raise RuntimeError(f"Refusing path traversal entry: {rel_path}")

        dest.parent.mkdir(parents=True, exist_ok=True)
        if comp_size > 0:
            raw = zlib.decompress(data[offset : offset + comp_size], -zlib.MAX_WBITS)
            if len(raw) != size:
                raise RuntimeError(f"Decompressed size mismatch for {rel_path}: {len(raw)} != {size}")
        else:
            raw = data[offset : offset + size]

        dest.write_bytes(raw)
        print(f"  [{i + 1:2d}/{num_files}] {rel_path} ({size:,} bytes)")

    print(f"Extraction complete -> {out_root}")


def main() -> int:
    parser = argparse.ArgumentParser(description="Extract .NET single-file bundle assemblies from Torpedia.exe")
    parser.add_argument(
        "--exe",
        type=Path,
        default=Path("Torpedia/Torpedia.exe"),
        help="Path to Torpedia.exe (default: Torpedia/Torpedia.exe)",
    )
    parser.add_argument(
        "--out",
        type=Path,
        default=Path("extracted"),
        help="Output directory for extracted assemblies (default: extracted)",
    )
    args = parser.parse_args()
    extract_bundle(args.exe, args.out)
    return 0


if __name__ == "__main__":
    sys.exit(main())
