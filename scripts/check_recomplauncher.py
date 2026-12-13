#!/usr/bin/env python3
"""Check a recomplauncher.json before publishing: the fields RecompLauncher needs, placeholders left in,
and {input:ID} references to inputs that do not exist. Reads only; never changes the file."""
from __future__ import annotations

import json
import re
import sys
from pathlib import Path

PLACEHOLDER_REPO = "OWNER/REPOSITORY"
TOKEN = re.compile(r"\{([a-z]+)(?::([^}]*))?\}")
KNOWN_TOKENS = {"input", "install", "local", "data", "home"}


def problems(manifest: object) -> list[str]:
    found: list[str] = []
    if not isinstance(manifest, dict):
        return ["the file must hold a JSON object"]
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
    return found


def main(arguments: list[str]) -> int:
    if not arguments:
        print("usage: check_recomplauncher.py recomplauncher.json [...]", file=sys.stderr)
        return 2
    failed = False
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
