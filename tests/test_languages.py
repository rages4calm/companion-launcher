"""Every text the launcher shows is in every language file, with the same placeholders (scripts/check_languages.py)."""
import subprocess
import sys
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent


class LanguageFiles(unittest.TestCase):
    def test_language_files_are_complete(self):
        result = subprocess.run([sys.executable, str(ROOT / "scripts" / "check_languages.py")], capture_output=True, text=True, encoding="utf-8", env=None)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)


if __name__ == "__main__":
    unittest.main()
