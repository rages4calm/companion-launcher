#!/usr/bin/env python3
"""Pack a game's built folder into a release file RecompLauncher installs cleanly (its DEVELOPERS.md, "Releases that
install cleanly"): one portable archive per system, named for the system and CPU, with recomplauncher.json at the top
beside the program. Refuses to pack what must never ship: installers, a recompdata folder, and files of the kinds the
manifest asks the player for (their own ROM or disc), so a test copy left in the build folder cannot leak.

    package_recomplauncher.py --build out/win-x64 --manifest recomplauncher.json --name MyGame --version 1.2.0 \\
        --system windows --arch x64 --output dist

writes dist/MyGame-v1.2.0-Windows-x64.zip (Linux: .tar.xz, macOS: .zip holding the .app) and checks it with
check_recomplauncher.py --archive. Upload it to the GitHub release named in "repo". Never changes the build folder.
"""
from __future__ import annotations

import argparse
import importlib.util
import json
import re
import sys
import tarfile
import zipfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
_spec = importlib.util.spec_from_file_location("check_recomplauncher", HERE / "check_recomplauncher.py")
checker = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(checker)  # type: ignore[union-attr]

SYSTEMS = {"windows": ("Windows", ".zip"), "linux": ("Linux", ".tar.xz"), "macos": ("macOS", ".zip")}
ARCHES = ("x64", "arm64")


def player_extensions(manifest: dict) -> set[str]:
    """Extensions of the files the player supplies (inputs[].formats[].extensions): those never go in a release."""
    found: set[str] = set()
    for entry in manifest.get("inputs") or []:
        for kind in (entry.get("formats") or []) if isinstance(entry, dict) else []:
            if isinstance(kind, dict):
                found.update(str(extension).lower() for extension in kind.get("extensions") or [])
    found.discard("zip")   # a ROM may come zipped, but so may legitimate data; the build folder rarely holds zips anyway
    return found


def collect(build: Path, manifest: dict) -> list[Path]:
    refused: list[str] = []
    files: list[Path] = []
    blocked = player_extensions(manifest)
    for path in sorted(build.rglob("*")):
        relative = path.relative_to(build)
        if relative.parts[0].lower() == "recompdata":
            refused.append(f"{relative}: RecompLauncher creates recompdata itself; never ship it")
            continue
        if not path.is_file():
            continue
        name = path.name.lower()
        if name == "recomplauncher.json" and len(relative.parts) == 1:
            continue   # replaced by the checked manifest
        if name.endswith(".msi") or (name.startswith("setup") and name.endswith(".exe")):
            refused.append(f"{relative}: an installer; RecompLauncher never runs one")
        elif path.suffix.lower().lstrip(".") in blocked:
            refused.append(f"{relative}: a .{path.suffix.lower().lstrip('.')} file, the kind the player supplies; never ship game data")
        else:
            files.append(path)
    if refused:
        raise SystemExit("Not packed:\n  - " + "\n  - ".join(refused))
    return files


def package(build: Path, manifest_path: Path, name: str, version: str, system: str, arch: str, output: Path) -> Path:
    if not build.is_dir():
        raise SystemExit(f"{build} is not a folder")
    if not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9._-]{0,80}", name):
        raise SystemExit("--name must be letters, digits, '.', '_' or '-' (it becomes the file name)")
    if not re.fullmatch(r"\d+\.\d+\.\d+([-+][0-9A-Za-z.-]+)?", version):
        raise SystemExit("--version must look like 1.2.0")
    manifest = json.loads(manifest_path.read_text(encoding="utf-8-sig"))
    errors = [problem for problem in checker.problems(manifest) if not problem.startswith("warning:")]
    if errors:
        raise SystemExit(f"{manifest_path} is not ready:\n  - " + "\n  - ".join(errors))
    files = collect(build, manifest)
    label, extension = SYSTEMS[system]
    output.mkdir(parents=True, exist_ok=True)
    target = output / f"{name}-v{version}-{label}-{arch}{extension}"
    if target.exists():
        raise SystemExit(f"{target} already exists; nothing was written")
    manifest_bytes = (json.dumps(manifest, indent=2, ensure_ascii=False) + "\n").encode("utf-8")
    if extension == ".zip":
        with zipfile.ZipFile(target, "x", zipfile.ZIP_DEFLATED, compresslevel=9) as archive:
            archive.writestr("recomplauncher.json", manifest_bytes)
            for path in files:
                archive.write(path, path.relative_to(build).as_posix())
    else:
        import io
        with tarfile.open(target, "x:xz") as archive:
            info = tarfile.TarInfo("recomplauncher.json")
            info.size, info.mode = len(manifest_bytes), 0o644
            archive.addfile(info, io.BytesIO(manifest_bytes))
            for path in files:
                archive.add(path, path.relative_to(build).as_posix(), recursive=False)
    found = checker.archive_problems(target)
    problems = [problem for problem in found if "warning:" not in problem]
    if problems:
        target.unlink()
        raise SystemExit("The archive failed its own check:\n  - " + "\n  - ".join(problems))
    for problem in found:
        print("  - " + problem)
    return target


def main(arguments: list[str]) -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--build", required=True, type=Path, help="the built game folder (what the player runs)")
    parser.add_argument("--manifest", required=True, type=Path, help="recomplauncher.json")
    parser.add_argument("--name", required=True, help="file-name stem, e.g. MyGame")
    parser.add_argument("--version", required=True, help="release version, e.g. 1.2.0")
    parser.add_argument("--system", required=True, choices=sorted(SYSTEMS))
    parser.add_argument("--arch", required=True, choices=ARCHES)
    parser.add_argument("--output", required=True, type=Path, help="folder for the release file")
    options = parser.parse_args(arguments)
    target = package(options.build.resolve(), options.manifest, options.name, options.version, options.system, options.arch, options.output.resolve())
    print(target)
    return 0


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
