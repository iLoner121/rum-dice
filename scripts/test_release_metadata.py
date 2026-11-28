import unittest

from release_metadata import read_notes, read_version


class ReleaseMetadataTests(unittest.TestCase):
    def test_approved_notes_are_selected_by_exact_version(self):
        changelog = """# Changelog

## [1.4.30](https://example.org/compare/v1.4.3...v1.4.30) (2026-11-28)

### Features

* A later release

## [1.4.3](https://example.org/compare/v1.4.2...v1.4.3) (2026-10-10)

### Bug Fixes

* Preserve data
"""
        self.assertEqual("### Bug Fixes\n\n* Preserve data\n", read_notes(changelog, "v1.4.3"))
        with self.assertRaises(ValueError):
            read_notes(changelog, "v1.4.2")

    def test_legacy_or_bootstrap_versions_cannot_be_published(self):
        for manifest in ('{".":"0.0.0"}', '{".":"0.6.2.2"}', '{".":"v1.4.3"}'):
            with self.subTest(manifest=manifest), self.assertRaises(ValueError):
                read_version(manifest)

    def test_stable_version_is_formatted_for_the_tag(self):
        self.assertEqual("v0.7.0", read_version('{".":"0.7.0"}'))


class ApprovedPublicationTests(unittest.TestCase):
    def test_new_release_uploads_the_approved_assets_before_publication(self):
        from pathlib import Path
        from unittest.mock import patch
        from draft_release import draft

        source = Path("assets")
        notes = Path("approved.md")
        sha = "a" * 40
        with patch("draft_release.check_assets", return_value=[source / "approved.zip"]), patch(
            "draft_release.gh", side_effect=["[]", "", "", "", sha]
        ) as github:
            draft(source, "v0.7.0", sha, publish=True, notes=notes)
        upload, publication, tag_check = [call.args for call in github.call_args_list[2:]]
        self.assertEqual(("release", "create", "v0.7.0", "--target", sha, "--draft",
                          "--notes-file", str(notes), str(source / "approved.zip")), upload)
        self.assertEqual(("release", "edit", "v0.7.0", "--notes-file", str(notes), "--draft=false"), publication)
        self.assertEqual(("api", "repos/{owner}/{repo}/commits/v0.7.0", "--jq", ".sha"), tag_check)

    def test_rejected_archive_cannot_call_github(self):
        from pathlib import Path
        from unittest.mock import patch
        from draft_release import draft

        with patch("draft_release.check_assets", side_effect=RuntimeError("invalid archive")), patch(
            "draft_release.gh"
        ) as github:
            with self.assertRaisesRegex(RuntimeError, "invalid archive"):
                draft(Path("assets"), "v0.7.0", "a" * 40, publish=True, notes=Path("approved.md"))
            github.assert_not_called()
