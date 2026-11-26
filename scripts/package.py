#!/usr/bin/env python3
"""Create a portable ZIP and SHA-256 manifest for Glizz Chat releases."""
from __future__ import annotations

import argparse
import hashlib
from pathlib import Path
import zipfile


def sha256(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def create_zip(stage: Path, output: Path) -> Path:
    output.mkdir(parents=True, exist_ok=True)
    archive = output / "Glizz-Chat-win-x64.zip"
    with zipfile.ZipFile(archive, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=9) as bundle:
        for path in sorted(stage.rglob("*")):
            if path.is_file():
                bundle.write(path, path.relative_to(stage).as_posix())
    return archive


def write_checksums(paths: list[Path], output: Path) -> Path:
    output.mkdir(parents=True, exist_ok=True)
    manifest = output / "SHA256SUMS.txt"
    lines = [f"{sha256(path)}  {path.name}" for path in sorted(paths) if path.is_file()]
    manifest.write_text("\n".join(lines) + "\n", encoding="utf-8")
    return manifest


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--stage", type=Path)
    parser.add_argument("--output", type=Path, default=Path("artifacts/dist"))
    parser.add_argument("--checksums", nargs="*", type=Path)
    args = parser.parse_args()

    if args.stage:
        if not args.stage.is_dir():
            raise SystemExit(f"Staging directory does not exist: {args.stage}")
        archive = create_zip(args.stage, args.output)
        print(f"Created {archive}")
    if args.checksums is not None:
        manifest = write_checksums([p.resolve() for p in args.checksums], args.output)
        print(f"Created {manifest}")
    if args.stage is None and args.checksums is None:
        parser.error("Use --stage to create the ZIP or --checksums to create the manifest.")


if __name__ == "__main__":
    main()