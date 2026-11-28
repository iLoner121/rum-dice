"""Read the approved package version and changelog at an immutable Git commit."""
import argparse
import json
from pathlib import Path
import re
import subprocess

from package import VERSION


def read_version(manifest):
    version = "v" + json.loads(manifest)["."]
    if not re.fullmatch(VERSION, version) or version == "v0.0.0":
        raise ValueError("Expected a release version above the bootstrap version")
    return version


def read_notes(changelog, version):
    sections = re.split(r"(?m)^## ", changelog)
    number = re.escape(version[1:])
    for section in sections[1:]:
        title, _, body = section.partition("\n")
        if re.match(rf"(?:\[{number}\](?:\([^\n]*\))?|{number})(?:\s|$)", title):
            if not body.strip():
                break
            return body.strip() + "\n"
    raise ValueError(f"Missing changelog notes for {version}")


def git_file(commit, name):
    return subprocess.check_output(["git", "show", f"{commit}:{name}"], encoding="utf-8")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("commit")
    parser.add_argument("--notes", type=Path)
    args = parser.parse_args()
    if not re.fullmatch(r"[0-9a-f]{40}", args.commit):
        parser.error("Expected a full commit SHA")
    manifest = ".release-please-manifest.json"
    version = read_version(git_file(args.commit, manifest))
    previous = git_file(f"{args.commit}^1", manifest)
    if json.loads(previous)["."] == version[1:]:
        raise SystemExit("The approved merge did not update the release version")
    notes = read_notes(git_file(args.commit, "CHANGELOG.md"), version)
    if args.notes:
        args.notes.write_text(notes, encoding="utf-8")
    print(version)
