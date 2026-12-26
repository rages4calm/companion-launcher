"""Checks the launcher's language files against the texts in its source.

Every text passed to Tr("...") or TrF($"..."), or marked /*tr*/ "...", must have a translation in every file under
src/Companion.Launcher.Core/Languages, with the same {0} {1} placeholders, and a file may not keep texts the source no
longer has. Tr("Play", "music") is the text "music|Play": the word before | says where it is used and is not translated.

    python scripts/check_languages.py                 check every file
    python scripts/check_languages.py --add xx-YY     write or complete a file for a new language, "" where a text is missing
"""

from __future__ import annotations

import json
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
SOURCE = ROOT / "src"
LANGUAGES = SOURCE / "Companion.Launcher.Core" / "Languages"
ESCAPES = {"n": "\n", "r": "\r", "t": "\t", "0": "\0", "\\": "\\", '"': '"', "'": "'"}
STRING = re.compile(r'[$@]*"')


def skip_char(text: str, i: int) -> int:
    i += 1
    while text[i] != "'":
        i += 2 if text[i] == "\\" else 1
    return i + 1


def skip_string(text: str, i: int) -> int:
    """The index after the string literal that starts (with its $ or @) at i."""
    prefix = ""
    while text[i] in "$@":
        prefix += text[i]
        i += 1
    if text.startswith('"""', i):
        quotes = len(re.match('"+', text[i:])[0])
        return text.index('"' * quotes, i + quotes) + quotes
    i += 1
    while True:
        if text[i] == '"':
            if "@" in prefix and text[i + 1 : i + 2] == '"':
                i += 2
                continue
            return i + 1
        if text[i] == "\\" and "@" not in prefix:
            i += 2
        elif text[i] == "{" and "$" in prefix:
            i = i + 2 if text[i + 1] == "{" else skip_hole(text, i)
        else:
            i += 1


def skip_hole(text: str, i: int) -> int:
    """The index after the interpolation hole that starts at i."""
    depth = 0
    while True:
        if STRING.match(text, i):
            i = skip_string(text, i)
            continue
        if text[i] == "'":
            i = skip_char(text, i)
            continue
        depth += (text[i] in "{([") - (text[i] in "})]")
        i += 1
        if depth == 0:
            return i


def literals(text: str):
    """(start, end) of every string literal, those inside interpolation holes included."""
    i = 0
    while i < len(text):
        if text.startswith("//", i):
            i = text.find("\n", i) + 1 or len(text)
        elif text.startswith("/*", i):
            i = text.index("*/", i) + 2
        elif text[i] == "'":
            i = skip_char(text, i)
        elif STRING.match(text, i):
            end = skip_string(text, i)
            yield i, end
            j = i
            if "$" in text[i : text.index('"', i)]:
                j = text.index('"', i) + 1
                while j < end - 1:
                    if text[j : j + 2] in ("{{", "}}"):
                        j += 2
                    elif text[j] == "{":
                        close = skip_hole(text, j)
                        for start, stop in literals(text[j + 1 : close - 1]):
                            yield j + 1 + start, j + 1 + stop
                        j = close
                    else:
                        j += 1
            i = end
        else:
            i += 1


def unescape(body: str) -> str:
    return re.sub(r"\\(u[0-9a-fA-F]{4}|.)", lambda m: chr(int(m[1][1:], 16)) if len(m[1]) > 1 else ESCAPES[m[1]], body)


def key_of(literal: str) -> str:
    """The text a literal is looked up by: itself, or for an interpolated one its format with {0}, {1}…"""
    quote = literal.index('"')
    prefix, body = literal[:quote], literal[quote + 1 : -1]
    if "@" in prefix or literal.startswith('"""', quote):
        raise ValueError("a translated text must be an ordinary string: " + literal[:60])
    if "$" not in prefix:
        return unescape(body)
    result, i, count = "", 0, 0
    while i < len(body):
        if body[i : i + 2] in ("{{", "}}"):
            result += body[i : i + 2]
            i += 2
        elif body[i] == "{":
            close = skip_hole(body, i)
            hole, depth, j, form = body[i + 1 : close - 1], 0, 0, ""
            while j < len(hole):
                if STRING.match(hole, j):
                    j = skip_string(hole, j)
                    continue
                depth += (hole[j] in "([{") - (hole[j] in ")]}")
                if depth == 0 and hole[j] in ",:":
                    form = hole[j:]
                    break
                j += 1
            result += "{" + str(count) + form + "}"
            count += 1
            i = close
        else:
            step = 6 if body[i : i + 2] == "\\u" else 2 if body[i] == "\\" else 1
            result += unescape(body[i : i + step])
            i += step
    return result


def source_texts() -> dict[str, str]:
    """Every text to translate and where it was first found."""
    found: dict[str, str] = {}
    for path in sorted(SOURCE.glob("*/*.cs")):
        text = path.read_text(encoding="utf-8-sig")
        for start, end in literals(text):
            before = text[max(0, start - 12) : start]
            if re.search(r"\bTrF?\($|/\*tr\*/ ?$", before):
                context = re.match(r', "([^"]+)"\)', text[end:]) if before.endswith("Tr(") else None
                found.setdefault((context[1] + "|" if context else "") + key_of(text[start:end]), f"{path.relative_to(ROOT).as_posix()}:{text.count(chr(10), 0, start) + 1}")
    return found


def holes(text: str) -> list[str]:
    return sorted(set(re.findall(r"\{\d+[^{}]*\}", text.replace("{{", "").replace("}}", ""))))


def problems(path: Path, texts: dict[str, str]) -> list[str]:
    """What is wrong with one language file, in words."""
    data = json.loads(path.read_text(encoding="utf-8"))
    given, found = data["texts"], []
    if data.get("language") != path.stem:
        found.append(f'"language" is {data.get("language")!r}, but the file is {path.name}')
    for text, place in texts.items():
        if not given.get(text):
            found.append(f"no translation: {text!r} ({place})")
        elif holes(text) != holes(given[text]):
            found.append(f"placeholders differ: {text!r} has {holes(text)}, its translation {holes(given[text])}")
        else:
            for side in (0, -1):   # texts that are joined to others keep the space that separates them
                if (text[side] == " ") != (given[text][side] == " "):
                    found.append(f"space at the {'start' if side == 0 else 'end'} differs: {text!r}")
    found += [f"not in the source any more: {text!r}" for text in given if text not in texts]
    return found


def add(code: str, texts: dict[str, str]) -> None:
    path = LANGUAGES / f"{code}.json"
    data = json.loads(path.read_text(encoding="utf-8")) if path.exists() else {"language": code, "name": code, "texts": {}}
    data["texts"] = {text: data["texts"].get(text, "") for text in texts}
    path.write_text(json.dumps(data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8", newline="\n")
    print(f"{path.relative_to(ROOT).as_posix()}: {sum(not value for value in data['texts'].values())} of {len(texts)} texts to translate")


def main() -> int:
    texts = source_texts()
    if "--add" in sys.argv:
        add(sys.argv[sys.argv.index("--add") + 1], texts)
        return 0
    failed = False
    for path in sorted(LANGUAGES.glob("*.json")):
        found = problems(path, texts)
        failed |= bool(found)
        print(f"{path.name}: {len(texts)} texts, {len(found)} problems")
        for line in found:
            print("  " + line)
    return int(failed)


if __name__ == "__main__":
    sys.exit(main())
