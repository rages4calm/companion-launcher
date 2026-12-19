import importlib.util
import json
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location("new_game", ROOT / "scripts" / "new_game.py")
generator = importlib.util.module_from_spec(spec)
spec.loader.exec_module(generator)


def load_checker():
    checker_spec = importlib.util.spec_from_file_location("check_recomplauncher", ROOT / "scripts" / "check_recomplauncher.py")
    module = importlib.util.module_from_spec(checker_spec)
    checker_spec.loader.exec_module(module)
    return module


class GeneratorTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory(prefix="CompanionGenerator-")
        self.addCleanup(self.temporary.cleanup)
        self.root = Path(self.temporary.name)
        self.feed = self.root / "feed & space"
        self.feed.mkdir()
        for package in ("Companion.Launcher.Core", "Companion.Launcher.Windows", "Companion.Launcher.Avalonia", "Companion.Launcher.Android", "Companion.Launcher.Updates", "Companion.Launcher.Input", "Companion.Launcher.RetroAchievements", "Companion.Launcher.Music", "Companion.Launcher.Languages"):
            (self.feed / f"{package}.0.10.0.nupkg").write_bytes(b"synthetic test marker")

    def test_reuse_and_isolation(self):
        a, b = self.root / "a", self.root / "b"
        generator.create("game-a", 'A "Quoted" Game', a, self.feed)
        generator.create("game-b", "Game B", b, self.feed)
        self.assertNotEqual((a / "GameAdapter.cs").read_text(), (b / "GameAdapter.cs").read_text())
        self.assertIn('Version="[0.10.0]"', (a / "Game.Companion.csproj").read_text())
        self.assertNotIn("ProjectReference", (a / "Game.Companion.csproj").read_text())
        self.assertIn("&amp;", (a / "nuget.config").read_text())
        self.assertIn("https://api.nuget.org/v3/index.json", (a / "nuget.config").read_text())
        self.assertIn('pattern="Companion.Launcher.*"', (a / "nuget.config").read_text())
        self.assertFalse((a / "src").exists())

    def test_portable_and_android_starters(self):
        for platform in ("desktop", "android"):
            output = self.root / platform
            generator.create("sample-" + platform, "Sample", output, self.feed, platform)
            project = (output / "Game.Companion.csproj").read_text()
            self.assertIn("Companion.Launcher.Avalonia", project)
            self.assertNotIn("UseWindowsForms", project)
            if platform == "android":
                self.assertIn("net10.0-android", project)
                self.assertIn("<AndroidEnableMarshalMethods>false</AndroidEnableMarshalMethods>", project)
                self.assertTrue((output / "Properties/AndroidManifest.xml").is_file())
                self.assertIn("AvaloniaAndroidApplication", (output / "MainActivity.cs").read_text())
                self.assertIn("Theme.AppCompat.NoActionBar", (output / "Resources/values/styles.xml").read_text())

    def test_retroachievements_and_controller_scaffolding(self):
        output = self.root / "scaffold"
        generator.create("scaffold", "Scaffold Game", output, self.feed)
        adapter = (output / "GameAdapter.cs").read_text()
        project = (output / "Game.Companion.csproj").read_text()
        for expected in ("IRetroAchievementsGame", "IControllerAwareGame", "IGameSaves", "TokenFileStore", "SnesRecompGamepadMap.SnesActions()", "CompanionInputIni.WriteFile", '"retroachievements.enabled"'):
            self.assertIn(expected, adapter)
        for package in ("Companion.Launcher.Input", "Companion.Launcher.RetroAchievements"):
            self.assertIn(f'Include="{package}" Version="[0.10.0]"', project)
        readme = (output / "README.md").read_text()
        self.assertNotIn("CompanionAchievements", readme + adapter)
        self.assertNotIn("HasAchievements", adapter)

    def test_requires_controller_and_retroachievements_packages(self):
        for package in ("Companion.Launcher.Input", "Companion.Launcher.RetroAchievements"):
            with self.subTest(package=package):
                marker = self.feed / f"{package}.0.10.0.nupkg"
                marker.unlink()
                with self.assertRaises(ValueError):
                    generator.create("valid", "Title", self.root / "not-created", self.feed)
                self.assertFalse((self.root / "not-created").exists())
                marker.write_bytes(b"synthetic test marker")

    def test_recomplauncher_manifest_and_setup_step(self):
        checker = load_checker()
        output = self.root / "rl"
        generator.create("rl-game", "RL Game", output, self.feed, repo="someone/rl-game",
                         dumps=(generator.parse_dump("USA:1048576:D2554270"),))
        manifest = json.loads((output / "recomplauncher.json").read_text(encoding="utf-8"))
        self.assertEqual(checker.problems(manifest), [])
        self.assertEqual(manifest["repo"], "someone/rl-game")
        self.assertEqual(manifest["inputs"][0]["dumps"], [{"name": "USA", "size": 1048576, "crc32": "d2554270"}])
        self.assertEqual(manifest["prepare"]["args"], ["--recomplauncher-prepare", "--rom={input:game}"])
        self.assertEqual(manifest["start"]["program"], ["rl-game.Companion.exe"])
        self.assertEqual(manifest["saves"], ["{local}/CompanionGames/rl-game"])
        adapter = (output / "GameAdapter.cs").read_text()
        self.assertIn("IRecompLauncherGame", adapter)
        self.assertIn('(1048576, "d2554270")', adapter)
        self.assertIn("CopierHeaderRule.Snes512", adapter)
        self.assertIn("--recomplauncher-prepare", (output / "README.md").read_text())

    def test_recomplauncher_placeholders_are_flagged(self):
        checker = load_checker()
        output = self.root / "draft"
        generator.create("draft", "Draft", output, self.feed, "desktop", rom_extensions=(".NES",))
        manifest = json.loads((output / "recomplauncher.json").read_text(encoding="utf-8"))
        found = checker.problems(manifest)
        self.assertTrue(any("placeholder" in problem for problem in found))
        self.assertTrue(any(problem.startswith("warning:") and "dumps" in problem for problem in found))
        self.assertEqual(manifest["inputs"][0]["formats"][0]["extensions"], ["nes"])
        self.assertEqual(manifest["start"]["program"], ["draft.Companion.exe", "draft.Companion"])
        self.assertIn("RecompLauncherPrepare.IsRequested(args)", (output / "Program.cs").read_text())
        self.assertIn("CopierHeaderRule.Ines16", (output / "GameAdapter.cs").read_text())
        self.assertFalse((self.root / "android").exists())
        generator.create("droid", "Droid", self.root / "android", self.feed, "android")
        self.assertFalse((self.root / "android" / "recomplauncher.json").exists())

    def test_recomplauncher_arguments_are_validated_before_writing(self):
        for kwargs in ({"repo": "not a repo"}, {"rom_extensions": ("s fc",)}, {"rom_extensions": ()}):
            with self.subTest(kwargs=kwargs), self.assertRaises(ValueError):
                generator.create("valid", "Title", self.root / "not-created", self.feed, **kwargs)
            self.assertFalse((self.root / "not-created").exists())
        for value in ("USA:12:xyz", "USA:0:00000000", ":12:00000000", "12:00000000"):
            with self.subTest(dump=value), self.assertRaises(ValueError):
                generator.parse_dump(value)

    def test_checker_catches_broken_manifests(self):
        checker = load_checker()
        good = {"format": 1, "name": "G", "repo": "a/b",
                "inputs": [{"id": "game", "label": "ROM", "formats": [{"type": "file", "extensions": ["sfc"]}],
                            "dumps": [{"name": "USA", "size": 1, "crc32": "0000abcd"}]}],
                "start": {"program": ["g.exe"], "args": ["{input:game}"]}}
        self.assertEqual(checker.problems(good), [])
        cases = {
            "format": {**good, "format": 2},
            "repo": {**good, "repo": "nope"},
            "input:rom": {**good, "start": {"program": ["g.exe"], "args": ["{input:rom}"]}},
            "relative": {**good, "start": {"program": ["../g.exe"]}},
            "lowercase": {**good, "inputs": [{**good["inputs"][0], "formats": [{"type": "file", "extensions": [".SFC"]}]}]},
            "crc32": {**good, "inputs": [{**good["inputs"][0], "dumps": [{"name": "USA", "size": 1, "crc32": "XYZ"}]}]},
            "start": {k: v for k, v in good.items() if k != "start"},
        }
        for needle, manifest in cases.items():
            with self.subTest(case=needle):
                errors = [p for p in checker.problems(manifest) if not p.startswith("warning:")]
                self.assertTrue(errors, needle)

    def test_never_overwrites(self):
        output = self.root / "existing"
        output.mkdir()
        marker = output / "owner.txt"
        marker.write_text("keep")
        with self.assertRaises(ValueError):
            generator.create("valid", "Valid", output, self.feed)
        self.assertEqual(marker.read_text(), "keep")
        self.assertEqual(len(list(output.iterdir())), 1)

    def test_rejects_unsafe_identity_before_writing(self):
        for value in ("..", "../outside", "con", "con.txt", "lpt1", "bad.", "UPPER", "bad name"):
            with self.subTest(value=value), self.assertRaises(ValueError):
                generator.create(value, "Title", self.root / "not-created", self.feed)
            self.assertFalse((self.root / "not-created").exists())

    def test_requires_updater_package_on_feed(self):
        (self.feed / "Companion.Launcher.Updates.0.10.0.nupkg").unlink()
        with self.assertRaises(ValueError):
            generator.create("valid", "Title", self.root / "not-created", self.feed)
        self.assertFalse((self.root / "not-created").exists())

    def test_requires_both_pinned_packages(self):
        (self.feed / "Companion.Launcher.Core.0.10.0.nupkg").unlink()
        with self.assertRaises(ValueError):
            generator.create("valid", "Title", self.root / "not-created", self.feed)
        self.assertFalse((self.root / "not-created").exists())


if __name__ == "__main__":
    unittest.main()
