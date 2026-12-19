#!/usr/bin/env python3
"""Check a recomplauncher.json (or a release archive) before publishing, against RecompLauncher's developer guide
(github.com/elripalda/RecompLauncher, docs/DEVELOPERS.md, as of December 2026): the fields it needs, placeholders left
in, {input:ID} references to inputs that do not exist, paths outside {install}/{data} (errors there since
2026-12-02), deprecated fields, and, with --archive, how a release file is named and laid out. Reads only.

    check_recomplauncher.py recomplauncher.json
    check_recomplauncher.py --archive MyGame-v1.0.0-Windows-x64.zip
"""
from __future__ import annotations

import json
import re
import sys
from pathlib import Path

PLACEHOLDER_REPO = "OWNER/REPOSITORY"
TOKEN = re.compile(r"\{([a-z]+)(?::([^}]*))?\}")
# {install} and {data} are where a game may write; {pad} is the controller family. The others can only be read
# (a "check" may look there) and are errors in saves, config, folders, start and prepare.
WRITABLE_TOKENS = {"input", "install", "data", "pad"}
READ_ONLY_TOKENS = {"documents", "local", "config", "appdata", "home"}
KNOWN_TOKENS = WRITABLE_TOKENS | READ_ONLY_TOKENS
TOP_LEVEL = {"$schema", "format", "name", "repo", "inputs", "game", "start", "prepare", "config", "settings", "groups",
             "saves", "android_saves", "android_saves_shared", "games", "folders", "actions", "exit_codes", "looks",
             "mods", "system", "retroachievements"}


def problems(manifest: object) -> list[str]:
    found: list[str] = []
    if not isinstance(manifest, dict):
        return ["the file must hold a JSON object"]
    unknown = sorted(set(manifest) - TOP_LEVEL)
    if unknown:
        found.append("unknown top-level field(s) " + ", ".join(unknown) + ": RecompLauncher skips a file that fails its schema")
    if "$schema" not in manifest:
        found.append('warning: add "$schema": "https://recomplauncher.com/schema/recomplauncher.json" so editors check it as you type')
    if "game" in manifest:
        found.append('warning: the top-level "game" field is deprecated (read until RecompLauncher 1.0); use an inputs entry with "id": "game"')
    if manifest.get("format") != 1:
        found.append('"format" must be 1')
    if not isinstance(manifest.get("name"), str) or not manifest["name"].strip():
        found.append('"name" is missing')
    repo = manifest.get("repo")
    if repo == PLACEHOLDER_REPO:
        found.append('"repo" is still the placeholder; set it to the GitHub OWNER/NAME that publishes releases')
    elif not isinstance(repo, str) or not re.fullmatch(r"[A-Za-z0-9-]{1,39}/[A-Za-z0-9._-]{1,100}", repo):
        found.append('"repo" must be OWNER/NAME')

    inputs = manifest.get("inputs", [])
    ids: set[str] = set()
    if not isinstance(inputs, list):
        found.append('"inputs" must be a list')
        inputs = []
    for index, entry in enumerate(inputs):
        where = f"inputs[{index}]"
        if not isinstance(entry, dict):
            found.append(f"{where} must be an object")
            continue
        identifier = entry.get("id")
        if not isinstance(identifier, str) or not identifier:
            found.append(f'{where} needs an "id"')
        elif identifier in ids:
            found.append(f'{where}: id "{identifier}" is used twice')
        else:
            ids.add(identifier)
        if not isinstance(entry.get("label"), str) or not entry["label"].strip():
            found.append(f'{where} needs a "label" telling the player which file to choose')
        formats = entry.get("formats")
        if not isinstance(formats, list) or not formats:
            found.append(f'{where} needs "formats"')
        else:
            for kind in formats:
                if not isinstance(kind, dict) or kind.get("type") not in ("file", "folder"):
                    found.append(f'{where}: each format needs "type" "file" or "folder"')
                elif kind["type"] == "file":
                    extensions = kind.get("extensions")
                    if not isinstance(extensions, list) or not extensions:
                        found.append(f"{where}: a file format needs extensions")
                    elif any(not isinstance(e, str) or e.startswith(".") or e != e.lower() for e in extensions):
                        found.append(f"{where}: extensions are lowercase and written without the dot")
        if isinstance(entry.get("shared"), str) and entry["shared"].startswith("switch."):
            found.append(f'warning: {where}: "shared": "{entry["shared"]}" is legacy; keys are now role "key" inputs')
        dumps = entry.get("dumps")
        if dumps is None:
            if entry.get("check") is None and any(isinstance(k, dict) and k.get("type") == "file" for k in formats or []):
                found.append(f'warning: {where} has no "dumps", so RecompLauncher accepts any file there; '
                             'add name/size/crc32 for each supported ROM unless the launcher checks it itself')
        elif not isinstance(dumps, list) or not dumps:
            found.append(f'{where}: "dumps" must be a non-empty list')
        else:
            for dump in dumps:
                if not isinstance(dump, dict) or not isinstance(dump.get("name"), str) \
                        or not isinstance(dump.get("size"), int) or dump["size"] <= 0 \
                        or not isinstance(dump.get("crc32"), str) or not re.fullmatch(r"[0-9a-f]{8}", dump["crc32"]):
                    found.append(f'{where}: each dump needs "name", a positive "size" and an 8-digit lowercase hex "crc32"')

    for section in ("start", "prepare"):
        step = manifest.get(section)
        if step is None:
            if section == "start":
                found.append('"start" is missing')
            continue
        if not isinstance(step, dict):
            found.append(f'"{section}" must be an object')
            continue
        program = step.get("program")
        if isinstance(program, str):
            program = [program]
        if not isinstance(program, list) or not program or any(not isinstance(p, str) or not p.strip() for p in program):
            found.append(f'"{section}.program" must name the program (or one per platform)')
        elif any(Path(p).is_absolute() or ".." in Path(p).parts for p in program):
            found.append(f'"{section}.program" must be relative to the install folder')
        args = step.get("args", [])
        if not isinstance(args, list) or any(not isinstance(a, str) for a in args):
            found.append(f'"{section}.args" must be a list of strings')
            args = []
        texts = list(args) + [v for v in (step.get("env") or {}).values() if isinstance(v, str)] + list(step.get("done") or [])
        for text in texts:
            for kind, value in TOKEN.findall(text):
                if kind not in KNOWN_TOKENS:
                    found.append(f'"{section}": unknown placeholder {{{kind}}} in {text!r}')
                elif kind == "input" and value not in ids:
                    found.append(f'"{section}": {{input:{value}}} does not match any input id')
    found.extend(path_problems(manifest))
    if "saves" not in manifest:
        found.append('warning: no "saves": RecompLauncher cannot back up or cloud-save this game')
    return found


def _strings(value: object):
    if isinstance(value, str):
        yield value
    elif isinstance(value, list):
        for item in value:
            yield from _strings(item)
    elif isinstance(value, dict):
        for item in value.values():
            yield from _strings(item)


def path_problems(manifest: dict) -> list[str]:
    """Paths a game writes must stay under {install} or {data}; ".." is never allowed."""
    found: list[str] = []
    for section in ("saves", "config", "folders", "start", "prepare"):
        for text in _strings(manifest.get(section)):
            for kind, _ in TOKEN.findall(text):
                if kind in READ_ONLY_TOKENS:
                    found.append(f'"{section}": {{{kind}}} is read-only; a game writes only under {{install}} or {{data}} ({text!r})')
            if re.search(r"(^|[\\/])\.\.([\\/]|$)", text):
                found.append(f'"{section}": ".." is not allowed in {text!r}')
    return found


OS_WORDS = {"windows": ("windows", "win64", "win32", "win"), "linux": ("linux", "appimage"), "macos": ("macos", "mac", "osx", "darwin")}
ARCH_WORDS = ("x64", "x86_64", "amd64", "arm64", "aarch64", "x86", "universal")
ARCHIVES = (".zip", ".7z", ".tar.gz", ".tar.xz", ".tar.zst", ".appimage", ".apk")
IGNORED = ("debug", "symbols", "pdb", "source")


def archive_problems(path: Path) -> list[str]:
    """A release file as RecompLauncher sees it: named for its system and CPU, portable (no installer), not taken
    for debug files, with recomplauncher.json at the top beside the program (a single top folder is unwrapped)."""
    import tarfile
    import zipfile
    found: list[str] = []
    name = path.name.lower()
    words = re.split(r"[^a-z0-9_]+", name)
    if not name.endswith(ARCHIVES):
        found.append("not an archive RecompLauncher installs (.zip/.7z for Windows, .tar.gz/.tar.xz/.tar.zst or "
                     ".AppImage for Linux, a .zip holding the .app for macOS)")
    if not any(word in words or word in name for words_ in OS_WORDS.values() for word in words_):
        found.append("the name does not say which system it is for (Windows, Linux, macOS)")
    if not any(word in words or word in name for word in ARCH_WORDS):
        found.append("warning: the name does not say which CPU it is for (x64, arm64)")
    if any(word in name for word in IGNORED):
        found.append(f"the name contains one of {', '.join(IGNORED)}, so RecompLauncher never takes it for the game")
    if name.endswith(".appimage") or name.endswith(".7z") or name.endswith(".apk"):
        return found   # contents of these are not read here
    contents: dict[str, bytes] = {}
    try:
        if name.endswith(".zip"):
            with zipfile.ZipFile(path) as archive:
                names = [info.filename.rstrip("/") for info in archive.infolist()]
                for info in archive.infolist():
                    if info.filename.rsplit("/", 1)[-1] == "recomplauncher.json" and info.filename.count("/") <= 1:
                        contents[info.filename] = archive.read(info)
        else:
            with tarfile.open(path) as archive:
                names = []
                for info in archive.getmembers():
                    member = info.name.removeprefix("./").rstrip("/")
                    names.append(member)
                    if member.rsplit("/", 1)[-1] == "recomplauncher.json" and member.count("/") <= 1 and info.isfile():
                        contents[member] = archive.extractfile(info).read()
    except (OSError, zipfile.BadZipFile, tarfile.TarError) as error:
        return found + [f"cannot read the archive: {error}"]
    read = lambda member: contents[member]
    names = [member for member in names if member]
    tops = {member.split("/")[0] for member in names}
    prefix = ""
    if len(tops) == 1 and any("/" in member for member in names):
        prefix = next(iter(tops)) + "/"   # one top-level folder is unwrapped
    top = {member[len(prefix):] for member in names if member.startswith(prefix) and "/" not in member[len(prefix):]}
    lowered = {member.lower() for member in top}
    if any(member.endswith(".msi") or (member.startswith("setup") and member.endswith(".exe")) or member.endswith("installer.exe") for member in lowered):
        found.append("contains an installer; RecompLauncher never runs one (ship the portable folder)")
    if any(member[len(prefix):].split("/")[0].lower() == "recompdata" for member in names if member.startswith(prefix)):
        found.append("contains a recompdata folder; RecompLauncher creates that itself, never ship one")
    if "recomplauncher.json" not in top:
        found.append("recomplauncher.json is not at the top of the archive beside the program, so RecompLauncher never reads it")
        return found
    try:
        manifest = json.loads(read(prefix + "recomplauncher.json").decode("utf-8-sig"))
    except (ValueError, KeyError) as error:
        return found + [f"recomplauncher.json in the archive cannot be read: {error}"]
    found.extend("recomplauncher.json: " + problem for problem in problems(manifest))
    programs = (manifest.get("start") or {}).get("program") if isinstance(manifest, dict) else None
    programs = [programs] if isinstance(programs, str) else programs if isinstance(programs, list) else []
    if programs and not any(program in top or any(member.startswith(program + "/") for member in (m[len(prefix):] for m in names)) for program in programs):
        found.append("none of start.program (" + ", ".join(programs) + ") is in the archive")
    return found


def main(arguments: list[str]) -> int:
    if not arguments:
        print("usage: check_recomplauncher.py recomplauncher.json [...] | --archive RELEASE-FILE [...]", file=sys.stderr)
        return 2
    failed = False
    if arguments[0] == "--archive":
        for name in arguments[1:]:
            found = archive_problems(Path(name))
            errors = [problem for problem in found if "warning:" not in problem]
            failed |= bool(errors)
            print(f"{name}: " + (f"{len(errors)} problem(s)" if errors else "OK"))
            for problem in found:
                print("  - " + problem)
        return 1 if failed else 0
    for name in arguments:
        path = Path(name)
        try:
            manifest = json.loads(path.read_text(encoding="utf-8-sig"))
        except (OSError, ValueError) as error:
            print(f"{path}: cannot read: {error}")
            failed = True
            continue
        found = problems(manifest)
        errors = [problem for problem in found if not problem.startswith("warning:")]
        failed |= bool(errors)
        print(f"{path}: " + (f"{len(errors)} problem(s)" if errors else "OK"))
        for problem in found:
            print("  - " + problem)
    return 1 if failed else 0


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
