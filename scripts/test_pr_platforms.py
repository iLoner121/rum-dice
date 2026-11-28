import unittest

from pr_platforms import platforms


class PlatformSelectionTests(unittest.TestCase):
    def test_ordinary_pr_does_not_request_native_runners(self):
        self.assertEqual(set(), platforms(["Core/Service/EventManager.cs", "docs/platform.md"], set()))

    def test_shared_path_and_dependency_changes_request_both(self):
        for path in ("Core/Startup/Startup.cs", "tests/RumDice.Tests/FileLockTests.cs",
                     "scripts/check_release.py", "packages.publish.lock.json", "RumDice.csproj"):
            with self.subTest(path=path):
                self.assertEqual({"windows", "macos"}, platforms([path], set()))

    def test_platform_specific_script_and_explicit_label(self):
        self.assertEqual({"windows"}, platforms(["scripts/clean.ps1"], set()))
        self.assertEqual({"macos"}, platforms(["scripts/clean.sh"], set()))
        self.assertEqual({"macos"}, platforms(["Core/Service/EventManager.cs"], {"test:macos"}))
