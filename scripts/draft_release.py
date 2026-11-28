"""Attach verified artifacts and optionally publish the approved release."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import subprocess
import tempfile
from zipfile import ZipFile

from package import RIDS, VERSION


def gh(*args):
    return subprocess.check_output(["gh", *args], text=True)


def check_assets(directory, version, commit):
    archives = [directory / f"RumDice-{version}-{rid}.zip" for rid in RIDS]
    checksums = [path.with_suffix(".zip.sha256") for path in archives]
    if set(directory.iterdir()) != set(archives + checksums):
        raise RuntimeError("Expected one archive and checksum for each release target")
    for rid, archive, checksum in zip(RIDS, archives, checksums):
        expected = hashlib.sha256(archive.read_bytes()).hexdigest()
        if checksum.read_text(encoding="ascii").strip() != f"{expected}  {archive.name}":
            raise RuntimeError(f"Checksum mismatch: {archive.name}")
        with ZipFile(archive) as bundle:
            manifest = json.loads(bundle.read("package-info.json"))
        if manifest != {"commit": commit, "target": rid, "version": version, "channel": "release"}:
            raise RuntimeError(f"Release manifest mismatch: {archive.name}")
    return archives + checksums


def verify_existing_assets(release, assets):
    expected = {path.name: path for path in assets}
    existing = {asset["name"] for asset in release["assets"]}
    if existing - expected.keys():
        raise RuntimeError("The release has unexpected assets")
    with tempfile.TemporaryDirectory() as temp:
        for name in sorted(existing):
            gh("release", "download", release["tag_name"], "--pattern", name, "--dir", temp)
            if (Path(temp) / name).read_bytes() != expected[name].read_bytes():
                raise RuntimeError(f"Release asset differs from the verified file: {name}")
    return [path for path in assets if path.name not in existing]


def draft(directory, version, commit, publish=False, notes=None):
    assets = check_assets(directory, version, commit)
    releases = json.loads(gh("api", "repos/{owner}/{repo}/releases", "--paginate", "--slurp"))
    matches = [release for page in releases for release in page if release["tag_name"] == version]
    if len(matches) > 1:
        raise RuntimeError(f"Multiple releases use {version}")
    existing = matches[0] if matches else None
    if existing and not existing["draft"]:
        if not publish or gh("api", f"repos/{{owner}}/{{repo}}/commits/{version}", "--jq", ".sha").strip() != commit:
            raise RuntimeError(f"Release {version} already exists")
        if verify_existing_assets(existing, assets):
            raise RuntimeError("The published release is missing verified assets")
        return
    if gh("api", f"repos/{{owner}}/{{repo}}/git/matching-refs/tags/{version}",
          "--jq", f'.[] | select(.ref == "refs/tags/{version}") | .ref').strip():
        raise RuntimeError(f"Tag {version} already exists; refusing to reuse it")
    if existing:
        if existing["target_commitish"] != commit:
            raise RuntimeError(f"Draft {version} points to a different commit")
        missing = verify_existing_assets(existing, assets)
        if missing:
            gh("release", "upload", version, *(str(path) for path in missing))
    else:
        release_notes = ["--notes-file", str(notes)] if notes else ["--generate-notes"]
        gh("release", "create", version, "--target", commit, "--draft", *release_notes,
           *(str(path) for path in assets))
    if publish:
        gh("release", "edit", version, "--notes-file", str(notes), "--draft=false")
        tagged_commit = gh("api", f"repos/{{owner}}/{{repo}}/commits/{version}", "--jq", ".sha").strip()
        if tagged_commit != commit:
            raise RuntimeError(f"The published tag {version} does not point to the approved commit")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path)
    parser.add_argument("version")
    parser.add_argument("commit")
    parser.add_argument("--publish", action="store_true")
    parser.add_argument("--notes", type=Path)
    args = parser.parse_args()
    if not re.fullmatch(VERSION, args.version) or not re.fullmatch(r"[0-9a-f]{40}", args.commit):
        parser.error("Expected vMAJOR.MINOR.PATCH and a full commit SHA")
    if args.publish and not args.notes:
        parser.error("--publish requires the approved release notes")
    draft(args.directory, args.version, args.commit, args.publish, args.notes)
