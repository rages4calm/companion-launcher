"""Compile and run tests/runtime/companion_input_test.c against the launcher's golden companion-input.ini.

Skipped (not failed) when no C compiler is available. Set COMPANION_CC to choose one, and SDL3_INCLUDE to a folder
containing SDL3/SDL.h to also type-check the optional SDL3 helpers.
"""
import json
import os
import shutil
import subprocess
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
RUNTIME = ROOT / "tests" / "runtime"


def compiler():
    for candidate in (os.environ.get("COMPANION_CC"), "clang", "gcc", "cc"):
        if candidate and shutil.which(candidate):
            return shutil.which(candidate)
    return None


class RuntimeHeaderTests(unittest.TestCase):
    def setUp(self):
        self.cc = compiler()
        if not self.cc:
            self.skipTest("no C compiler (set COMPANION_CC)")
        self.temporary = tempfile.TemporaryDirectory(prefix="CompanionHeader-")
        self.addCleanup(self.temporary.cleanup)

    def test_header_reads_launcher_output(self):
        exe = Path(self.temporary.name) / ("companion_input_test.exe" if os.name == "nt" else "companion_input_test")
        build = subprocess.run([self.cc, "-std=c99", "-Wall", "-Wextra", "-Werror", "-O1", str(RUNTIME / "companion_input_test.c"), "-o", str(exe)]
                               # The MSVC toolchain (CI's Windows clang) has no separate libm.
                               + ([] if os.name == "nt" else ["-lm"]),
                               capture_output=True, text=True, timeout=120)
        self.assertEqual(build.returncode, 0, build.stderr)
        run = subprocess.run([str(exe), str(RUNTIME / "companion-input.golden.ini"), str(RUNTIME / "slug-vectors.txt")],
                             capture_output=True, text=True, timeout=60, cwd=self.temporary.name)
        self.assertEqual(run.returncode, 0, run.stdout + run.stderr)
        result = json.loads(run.stdout)
        self.assertTrue(result["passed"])
        self.assertGreaterEqual(result["checks"], 25)

    def test_header_tolerates_crt_deprecations(self):
        # The MSVC CRT marks these deprecated, and games often build with -Werror. Simulate that on any compiler.
        source = Path(self.temporary.name) / "deprecated.c"
        source.write_text(
            '#include <stdio.h>\n#include <string.h>\n'
            # Fortified C libraries (macOS, glibc with _FORTIFY_SOURCE) define these as macros.
            '#undef sscanf\n#undef strcpy\n#undef fopen\n'
            '__attribute__((deprecated("use the _s form"))) int sscanf(const char *, const char *, ...);\n'
            '__attribute__((deprecated("use the _s form"))) char *strcpy(char *, const char *);\n'
            '__attribute__((deprecated("use the _s form"))) FILE *fopen(const char *, const char *);\n'
            '#define COMPANION_INPUT_IMPLEMENTATION\n#include "companion_input.h"\n'
            'int main(void) { static ci_config c; return ci_parse(&c, ""); }\n')
        build = subprocess.run([self.cc, "-std=c99", "-fsyntax-only", "-Wall", "-Wextra", "-Werror", "-I", str(ROOT / "runtime"), str(source)],
                               capture_output=True, text=True, timeout=120)
        self.assertEqual(build.returncode, 0, build.stderr)

    def test_header_compiles_as_cpp(self):
        source = Path(self.temporary.name) / "cpp.cpp"
        source.write_text('#define COMPANION_INPUT_IMPLEMENTATION\n#include "companion_input.h"\nint main() { static ci_config c; return ci_parse(&c, "") ; }\n')
        cxx = shutil.which("clang++") if self.cc.endswith(("clang", "clang.exe", "cc.exe")) else shutil.which("g++")
        if not cxx:
            self.skipTest("no C++ compiler")
        build = subprocess.run([cxx, "-fsyntax-only", "-Wall", "-Werror", "-I", str(ROOT / "runtime"), str(source)], capture_output=True, text=True, timeout=120)
        self.assertEqual(build.returncode, 0, build.stderr)

    def test_sdl3_helpers_type_check(self):
        include = os.environ.get("SDL3_INCLUDE")
        if not include or not (Path(include) / "SDL3" / "SDL.h").is_file():
            self.skipTest("set SDL3_INCLUDE to check the SDL3 helpers")
        source = Path(self.temporary.name) / "sdl.c"
        source.write_text('#define COMPANION_INPUT_IMPLEMENTATION\n#define COMPANION_INPUT_SDL3\n#include "companion_input.h"\n')
        build = subprocess.run([self.cc, "-std=c99", "-fsyntax-only", "-Wall", "-Wextra", "-Werror", "-I", include, "-I", str(ROOT / "runtime"), str(source)],
                               capture_output=True, text=True, timeout=120)
        self.assertEqual(build.returncode, 0, build.stderr)


if __name__ == "__main__":
    unittest.main()
